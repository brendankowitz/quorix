// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Quorix.FinancialSkills.Importer.Mapping;
using Quorix.FinancialSkills.Importer.Wire;

namespace Quorix.FinancialSkills.Importer.Publishing;

/// <summary>
/// Sends a plan's ready writes in order, one at a time, recording each in the state file before it is sent and
/// again once Quorix answers.
/// </summary>
/// <remarks>
/// <para>Idempotency has two layers. Each attempt carries a fresh random <c>Idempotency-Key</c>, saved with the
/// exact body in a pending state entry before it is sent. A pending write is resent byte for byte with its key
/// on the next run, so Quorix replays its first answer instead of writing again (within its 24-hour key
/// window). Across runs, the state file is the record: a published item is skipped.</para>
/// <para>A pending entry is dropped only on an answer that proves the write did not happen: a refusal Quorix
/// gives after consulting the key. Quota (429) and authentication (401, 403, 428) refusals can come before the key
/// is consulted, so a resent write keeps its pending entry through them. A definitive refusal drops the entry,
/// so the next attempt gets a new key instead of the server's cached refusal.</para>
/// <para>The run stops at the first sign that later writes would fail the same way (quota, authentication, an
/// unreachable or failing server); the remaining ready items are reported as deferred.</para>
/// </remarks>
public sealed class Publisher(QuorixClient client, StateFile state, TimeProvider timeProvider)
{
    public async Task<PublishReport> PublishAsync(ImportPlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ImmutableArray<ItemResult>.Builder results = ImmutableArray.CreateBuilder<ItemResult>();
        string? stop = null;
        foreach (PlannedWrite item in plan.Items)
        {
            ItemResult result = item.Status switch
            {
                PlanStatus.Published => new ItemResult(item.Key, ItemOutcome.Skipped, state.Entries.TryGetValue(item.Key, out StateEntry? entry) ? entry.Node : null, item.Reason, null),
                PlanStatus.Invalid => new ItemResult(item.Key, ItemOutcome.Invalid, null, item.Reason, null),
                PlanStatus.Deferred => new ItemResult(item.Key, ItemOutcome.Deferred, null, item.Reason, null),
                _ when stop is not null => new ItemResult(item.Key, ItemOutcome.Deferred, null, $"Not sent: the run stopped because {stop}", null),
                _ => await SendAsync(item, reason => stop = reason, cancellationToken),
            };
            results.Add(result);
        }

        return new PublishReport(results.ToImmutable(), stop);
    }

    /// <summary>A new idempotency key for one attempt: random, so a retried refusal is never replayed from the server's key cache.</summary>
    public static string NewIdempotencyKey() => "fsi-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));

    private async Task<ItemResult> SendAsync(PlannedWrite item, Action<string> stopRun, CancellationToken cancellationToken)
    {
        foreach (string dependency in item.DependsOn)
        {
            if (!state.Entries.TryGetValue(dependency, out StateEntry? done) || done.Status != StateEntry.Published)
            {
                return new ItemResult(item.Key, ItemOutcome.Deferred, null, $"Not sent: it needs {dependency}, which is not published yet.", null);
            }
        }

        if (!WriteRoutes.IsKnown(item.Path))
        {
            return new ItemResult(item.Key, ItemOutcome.Failed, null, $"Not sent: {item.Path} is not a route the importer writes to.", null);
        }

        string body;
        string key;
        IReadOnlyList<string> claimKeys;
        bool resent = false;
        if (state.Entries.TryGetValue(item.Key, out StateEntry? pending) && pending is { Status: StateEntry.Pending, Body: not null, IdempotencyKey: not null })
        {
            // An earlier run sent this and never recorded the answer: resend it unchanged so the server replays.
            (body, key, claimKeys, resent) = (pending.Body, pending.IdempotencyKey, pending.ClaimKeys, true);
        }
        else
        {
            if (item.Body is null)
            {
                return new ItemResult(item.Key, ItemOutcome.Failed, null, "Nothing to send: the plan has no body for this item.", null);
            }

            // The claims were checked against the entry close Quorix would take when the plan was made; once that
            // can have moved, the plan is stale and the next run plans the item again.
            if (item.SendBy is { } sendBy && timeProvider.GetUtcNow() >= sendBy)
            {
                return new ItemResult(item.Key, ItemOutcome.Deferred, null, $"Not sent: its claims were checked against the market close {(int)MarketDeadlines.AcceptanceMargin.TotalMinutes} minutes after {Invariant.Minute(sendBy)} UTC, and Quorix may now accept it after that close. Run the import again to plan it afresh.", null);
            }

            if (References.Keys(item.Body).FirstOrDefault(k => !state.Entries.TryGetValue(k, out StateEntry? done) || done is not { Status: StateEntry.Published, Node: not null }) is { } missing)
            {
                return new ItemResult(item.Key, ItemOutcome.Deferred, null, $"Not sent: it refers to {missing}, which is not published yet.", null);
            }

            JsonObject resolved = References.Resolve(item.Body, k => state.Entries[k].Node!);
            body = resolved.ToJsonString(WireJson.Options);
            key = NewIdempotencyKey();
            claimKeys = item.ClaimKeys;
            await state.SetAsync(item.Key, new StateEntry(StateEntry.Pending, item.Path, key, body, claimKeys, null, null, null, null, timeProvider.GetUtcNow()), cancellationToken);
        }

        // Drops the pending entry of a first attempt that provably did not write; a resend keeps it, because the
        // first attempt may still have been accepted.
        async Task ForgetUnlessResentAsync()
        {
            if (!resent)
            {
                await state.RemoveAsync(item.Key, cancellationToken);
            }
        }

        HttpResponseMessage response;
        try
        {
            response = await client.PostAsync(item.Path, Encoding.UTF8.GetBytes(body), key, cancellationToken);
        }
        catch (QuorixAuthException exception)
        {
            // The token endpoint refused before the write was sent.
            await ForgetUnlessResentAsync();
            stopRun($"the agent could not get a token ({exception.Message})");
            return new ItemResult(item.Key, ItemOutcome.Failed, null, exception.Message, null);
        }
        catch (Exception exception) when (exception is HttpRequestException || (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            stopRun("the API could not be reached");
            return new ItemResult(item.Key, ItemOutcome.Failed, null, "The request did not complete; the next run resends it with the same idempotency key.", null);
        }

        using (response)
        {
            string text = await response.Content.ReadAsStringAsync(cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await AcceptedAsync(item, text, claimKeys, resent, cancellationToken);
            }

            JsonObject? problem = Parse(text);
            string code = Text(problem, "code") ?? string.Empty;
            string detail = Text(problem, "detail") ?? $"The API answered {(int)response.StatusCode}.";
            switch (response.StatusCode)
            {
                case HttpStatusCode.TooManyRequests:
                    await ForgetUnlessResentAsync();
                    stopRun($"a quota was reached ({detail})");
                    return new ItemResult(item.Key, ItemOutcome.Deferred, null, detail, problem);
                case HttpStatusCode.Conflict when code == "idempotency_conflict":
                    return new ItemResult(item.Key, ItemOutcome.Deferred, null, detail, problem);
                case HttpStatusCode.Conflict when item.Kind == WriteKind.Retrospective:
                    // Usually "no retrospective is owed": the thesis has not expired, been killed or been exited yet.
                    // Definitive, so the next run tries again with a new key.
                    await state.RemoveAsync(item.Key, cancellationToken);
                    return new ItemResult(item.Key, ItemOutcome.Deferred, null, detail, problem);
                case >= HttpStatusCode.MultipleChoices and < HttpStatusCode.BadRequest:
                    // Redirects are not followed (they could carry the token or body elsewhere). Whether the first
                    // attempt wrote is unknown, so the pending entry stays for the next run.
                    stopRun($"the API answered {(int)response.StatusCode} with a redirect, which the importer does not follow; check --api");
                    return new ItemResult(item.Key, ItemOutcome.Failed, null, $"The API answered {(int)response.StatusCode} (a redirect); it was not followed. The next run resends it with the same idempotency key.", problem);
                case >= HttpStatusCode.InternalServerError:
                    stopRun($"the server failed ({detail})");
                    return new ItemResult(item.Key, ItemOutcome.Failed, null, detail + " The next run resends it with the same idempotency key.", problem);
                case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or (HttpStatusCode)428:
                    await ForgetUnlessResentAsync();
                    stopRun($"the agent may not write ({detail})");
                    return new ItemResult(item.Key, ItemOutcome.Failed, null, detail, problem);
                default:
                    await state.RemoveAsync(item.Key, cancellationToken);
                    return new ItemResult(item.Key, ItemOutcome.Failed, null, detail, problem);
            }
        }
    }

    private async Task<ItemResult> AcceptedAsync(PlannedWrite item, string text, IReadOnlyList<string> claimKeys, bool resent, CancellationToken cancellationToken)
    {
        WriteResponse receipt = JsonSerializer.Deserialize<WriteResponse>(text, WireJson.Options)
            ?? throw new InvalidOperationException($"Quorix accepted {item.Key} with an empty answer.");
        List<string> claimIds = [.. receipt.Children.Where(c => c.StartsWith("cl_", StringComparison.Ordinal))];
        if (claimIds.Count != claimKeys.Count)
        {
            throw new InvalidOperationException($"Quorix accepted {item.Key} with {claimIds.Count} claims where {claimKeys.Count} were sent.");
        }

        Dictionary<string, string> claims = new(StringComparer.Ordinal);
        for (int i = 0; i < claimKeys.Count; i++)
        {
            claims[claimKeys[i]] = claimIds[i];
        }

        await state.SetAsync(item.Key, new StateEntry(StateEntry.Published, item.Path, null, null, claimKeys, receipt.Node, receipt.Version, receipt.AcceptedAt, claims, timeProvider.GetUtcNow()), cancellationToken);
        string? message = receipt.Replayed || resent ? "Accepted by an earlier attempt; recorded from the server's replay." : null;
        return new ItemResult(item.Key, ItemOutcome.Created, receipt.Node, message, null);
    }

    private static string? Text(JsonObject? problem, string name) =>
        problem?[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static JsonObject? Parse(string text)
    {
        try
        {
            return JsonNode.Parse(text) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
