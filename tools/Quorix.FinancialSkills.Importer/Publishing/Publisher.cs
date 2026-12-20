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
/// <para>Idempotency has two layers. Each write carries an <c>Idempotency-Key</c> derived from the item's journal
/// key and its exact body, so a retry within the server's 24-hour window replays the first answer instead of
/// writing again. Across runs, the state file is the record: a published item is skipped, and a pending one
/// (sent, answer never recorded) is resent byte for byte with its key.</para>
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

    /// <summary>The key for one item's write: its journal key and exact body, so a changed body never collides with an earlier attempt.</summary>
    public static string IdempotencyKey(string itemKey, string body)
    {
        ArgumentNullException.ThrowIfNull(itemKey);
        ArgumentNullException.ThrowIfNull(body);
        return "fsi-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(itemKey + "\n" + body)))[..48];
    }

    private async Task<ItemResult> SendAsync(PlannedWrite item, Action<string> stopRun, CancellationToken cancellationToken)
    {
        foreach (string dependency in item.DependsOn)
        {
            if (!state.Entries.TryGetValue(dependency, out StateEntry? done) || done.Status != StateEntry.Published)
            {
                return new ItemResult(item.Key, ItemOutcome.Deferred, null, $"Not sent: it needs {dependency}, which is not published yet.", null);
            }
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
            JsonObject resolved = References.Resolve(item.Body!, k => state.Entries[k].Node!);
            body = resolved.ToJsonString(WireJson.Options);
            key = IdempotencyKey(item.Key, body);
            claimKeys = item.ClaimKeys;
            await state.SetAsync(item.Key, new StateEntry(StateEntry.Pending, item.Path, key, body, claimKeys, null, null, null, null, timeProvider.GetUtcNow()), cancellationToken);
        }

        HttpResponseMessage response;
        try
        {
            response = await client.PostAsync(item.Path, Encoding.UTF8.GetBytes(body), key, cancellationToken);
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
                    await state.RemoveAsync(item.Key, cancellationToken);
                    stopRun($"a quota was reached ({detail})");
                    return new ItemResult(item.Key, ItemOutcome.Deferred, null, detail, problem);
                case HttpStatusCode.Conflict when code == "idempotency_conflict":
                    return new ItemResult(item.Key, ItemOutcome.Deferred, null, detail, problem);
                case HttpStatusCode.Conflict when item.Kind == WriteKind.Retrospective:
                    // Usually "no retrospective is owed": the thesis has not expired, been killed or been exited yet.
                    await state.RemoveAsync(item.Key, cancellationToken);
                    return new ItemResult(item.Key, ItemOutcome.Deferred, null, detail, problem);
                case >= HttpStatusCode.InternalServerError:
                    stopRun($"the server failed ({detail})");
                    return new ItemResult(item.Key, ItemOutcome.Failed, null, detail + " The next run resends it with the same idempotency key.", problem);
                case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or (HttpStatusCode)428:
                    await state.RemoveAsync(item.Key, cancellationToken);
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
