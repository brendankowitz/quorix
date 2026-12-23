// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Medino;
using Microsoft.Extensions.DependencyInjection;
using Quorix.Api.Idempotency;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Application.Attestations;
using Quorix.Application.Features.ReplayAcceptedWrite;
using Quorix.Application.Results;
using Quorix.Application.Writes;
using Quorix.DataLayer.InMemory;
using Quorix.DataLayer.InMemory.Queues;
using Quorix.DataLayer.InMemory.Stores;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Api.Tests;

/// <summary>
/// The write path of an attestation, a correction and a withdrawal, stopped at each of its writes: the record is stored
/// before its log leaf, and both the replay job and a retry under the same Idempotency-Key finish it exactly once.
/// </summary>
public sealed class AttestationWriteStopTests : IDisposable
{
    private const string Key = "attest-1";

    /// <summary>The writes in order. The first three leave nothing stored; from <see cref="Home"/> on the record is there.</summary>
    public enum WriteStep
    {
        Note,
        Enqueue,
        Index,
        Home,
        Log,
        Answer,
    }

    private readonly ProcessStop _process = new();
    private readonly ApiFactory _factory = new();
    private readonly InMemoryAttestationStore _attestations;
    private readonly InMemoryTransparencyLog _log;
    private readonly InMemoryQuotaStore _quotas;
    private readonly InMemoryAcceptedQueue _queue;

    public AttestationWriteStopTests()
    {
        InMemoryDatabase database = new();
        _attestations = new InMemoryAttestationStore(database);
        _log = new InMemoryTransparencyLog(database);
        _quotas = new InMemoryQuotaStore(database);
        _queue = new InMemoryAcceptedQueue(_factory.Clock);
        _factory.TestServices = services => services
            .AddSingleton(_process.Around<IAttestationStore>(_attestations))
            .AddSingleton(_process.Around<ITransparencyLog>(_log))
            .AddSingleton<IQuotaStore>(_quotas)
            .AddSingleton(_process.Around<IAcceptedQueue>(_queue))
            .AddSingleton(_process.Around<IIdempotencyStore>(new InMemoryIdempotencyStore(database)));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string, WriteStep, bool> Stops()
    {
        TheoryData<string, WriteStep, bool> stops = [];
        foreach (string action in new[] { "attest", "correct", "withdraw" })
        {
            foreach (WriteStep step in Enum.GetValues<WriteStep>().Where(s => s != WriteStep.Index || action == "attest"))
            {
                stops.Add(action, step, false);
                stops.Add(action, step, true);
            }
        }

        return stops;
    }

    public void Dispose() => _factory.Dispose();

    [Theory]
    [MemberData(nameof(Stops))]
    public async Task GivenAStopAtAWrite_WhenTheReplayJobRuns_ThenAStoredRecordGetsItsOneLeafAndNoOtherLeafExists(string action, WriteStep step, bool after)
    {
        // Arrange
        (TestAgent agent, QxId claim, object request, int before, DateTimeOffset _) = await StopAsync(action, step, after);
        using TestAgent attester = agent;
        bool stored = Stored(step, after);

        // Act: once when the message reappears, and once after nothing can still land; then a copy delivered again.
        ReplayOutcome? early = await ReplayAsync();
        int leavesEarly = (await LeavesAsync(claim)).Count;
        _factory.Clock.Advance(ReplayAcceptedWriteHandler.AbandonAfter);
        ReplayOutcome? late = await ReplayAsync();

        // Assert
        bool queued = step > WriteStep.Enqueue || (step == WriteStep.Enqueue && after);
        early.ShouldBe(!queued ? null : stored ? ReplayOutcome.Completed : ReplayOutcome.Deferred);
        late.ShouldBe(!queued || stored ? null : ReplayOutcome.Discarded);
        leavesEarly.ShouldBe(before + (stored ? 1 : 0));
        await ShouldLogExactlyTheHistoryAsync(claim, agent);

        // The agent's own retry, after the job, still gets the answer its first request would have had.
        JsonObject answer = await RetryAsync(agent, request, HttpStatusCode.OK);
        await ShouldBeTheFirstAnswerAsync(answer, action, claim, agent);
        await ShouldLogExactlyTheHistoryAsync(claim, agent);
    }

    [Theory]
    [MemberData(nameof(Stops))]
    public async Task GivenAStopAtAWrite_WhenTheAgentRetriesUnderTheSameKey_ThenItGetsTheOriginalAnswerAndTheRecordIsStoredAndLoggedOnce(string action, WriteStep step, bool after)
    {
        // Arrange
        (TestAgent agent, QxId claim, object request, int before, DateTimeOffset _) = await StopAsync(action, step, after);
        using TestAgent attester = agent;
        bool stored = Stored(step, after);
        bool noted = step > WriteStep.Note || after;
        DateTimeOffset stoppedAt = _factory.Clock.GetUtcNow();
        (await LeavesAsync(claim)).Count.ShouldBe(before + (step > WriteStep.Log || (step == WriteStep.Log && after) ? 1 : 0));

        // Act: the first process holds the key until its lease lapses, unless it recorded its answer.
        await RetryAsync(agent, request, step == WriteStep.Answer && after ? HttpStatusCode.OK : HttpStatusCode.Conflict);
        _factory.Clock.Advance(IdempotencyMiddleware.PendingLease + TimeSpan.FromSeconds(1));
        if (noted && !stored)
        {
            // Nothing is stored, but the first attempt's write may still land: the retry waits for that to end.
            await RetryAsync(agent, request, HttpStatusCode.Conflict);
            (await LeavesAsync(claim)).Count.ShouldBe(before);
            _factory.Clock.Advance(ReplayAcceptedWriteHandler.AbandonAfter);
        }

        JsonObject answer = await RetryAsync(agent, request, HttpStatusCode.OK);
        JsonObject again = await RetryAsync(agent, request, HttpStatusCode.OK);

        // Assert
        await ShouldBeTheFirstAnswerAsync(answer, action, claim, agent);
        again.ToJsonString().ShouldBe(answer.ToJsonString());
        await ShouldLogExactlyTheHistoryAsync(claim, agent);
        if (stored)
        {
            // The answer of the attempt that stopped, not of the retry; and one charge for the one record.
            DateTimeOffset.Parse((string)(action == "withdraw" ? answer["withdrawn_at"] : answer["attested_at"])!, CultureInfo.InvariantCulture).ShouldBeLessThan(stoppedAt.AddSeconds(1));
        }

        // A retry that finds nothing stored is a new request, and is charged as one; a resumed one is not.
        (await ChargesAsync(agent)).ShouldBe((action == "attest" ? 0 : 1) + (stored ? 1 : 2));

        // The first attempt's message, whenever it comes, changes nothing.
        await ReplayAsync();
        await ShouldLogExactlyTheHistoryAsync(claim, agent);
    }

    [Fact]
    public async Task GivenACorrectionAndAWithdrawalStoredAfterACrashedAttest_WhenItsKeyIsRetried_ThenTheAnswerIsStillTheAttests()
    {
        // Arrange
        (TestAgent agent, QxId claim, object request, int _, DateTimeOffset by) = await StopAsync("attest", WriteStep.Log, after: false);
        using TestAgent attester = agent;
        await SendAsync(agent, Body(claim, by, "correct", "71.5"), "correct-1", HttpStatusCode.OK);
        await SendAsync(agent, Body(claim, by, "withdraw"), "withdraw-1", HttpStatusCode.OK);
        _factory.Clock.Advance(IdempotencyMiddleware.PendingLease + TimeSpan.FromSeconds(1));

        // Act
        JsonObject answer = await RetryAsync(agent, request, HttpStatusCode.OK);

        // Assert
        ((string)answer["action"]!).ShouldBe("attest");
        ((bool)answer["created"]!).ShouldBeTrue();
        ((int)answer["corrections"]!).ShouldBe(0);
        answer["withdrawn_at"].ShouldBeNull();
        await ShouldLogExactlyTheHistoryAsync(claim, agent);
    }

    [Theory]
    [InlineData(nameof(IAttestationStore.GetAsync), 2)]
    [InlineData(nameof(IIdempotencyStore.CompleteAsync), 1)]
    public async Task GivenAStoredRecord_WhenARetryFailsWhileItsAnswerIsBuiltOrRecorded_ThenTheNextRetryIsAnsweredAtOnce(string failing, int call)
    {
        // Arrange: the first request died after its record was stored; the retry finishes the write and then meets a fault.
        (TestAgent agent, QxId claim, object request, _, _) = await StopAsync("attest", WriteStep.Log, after: true);
        using TestAgent attester = agent;
        _factory.Clock.Advance(Quorix.Api.Idempotency.IdempotentRequests.PendingLease);
        int seen = 0;
        _process.FailOnce((method, arguments) => method == failing && (failing != nameof(IIdempotencyStore.CompleteAsync) || arguments[0] is IdempotencyRecord { Response: not null }) && ++seen == call);
        await RetryAsync(agent, request, HttpStatusCode.InternalServerError);
        _process.Reached.ShouldBeTrue();

        // Act: no time passes, so a lease that was kept would still refuse this.
        JsonObject answer = await RetryAsync(agent, request, HttpStatusCode.OK);

        // Assert
        await ShouldBeTheFirstAnswerAsync(answer, "attest", claim, agent);
        await ShouldLogExactlyTheHistoryAsync(claim, agent);
    }

    // Everything before the stop: a due claim, an attester, for a correction or a withdrawal its report, and the request
    // that dies at the step. Also how many leaves the claim had before that request.
    private async Task<(TestAgent Agent, QxId Claim, object Request, int Leaves, DateTimeOffset By)> StopAsync(string action, WriteStep step, bool after)
    {
        (_, string claimId, DateTimeOffset by) = await AttestationEndpointTests.DueClaimAsync(_factory);
        TestAgent agent = await AttestationEndpointTests.ReadyAsync(_factory, TrustTier.Active);
        QxId claim = NodeRef.Parse(claimId).Id;
        if (action != "attest")
        {
            await SendAsync(agent, Body(claim, by, "attest"), "before", HttpStatusCode.OK);
        }

        await DrainAsync();
        int leaves = (await LeavesAsync(claim)).Count;
        object request = Body(claim, by, action, action == "correct" ? "71.5" : "71.25");
        _process.Arm(
            (method, arguments) => step switch
            {
                WriteStep.Note => method == nameof(IIdempotencyStore.CompleteAsync) && arguments[0] is IdempotencyRecord { Write: not null, Response: null },
                WriteStep.Enqueue => method == nameof(IAcceptedQueue.EnqueueAsync),
                WriteStep.Index => method == nameof(IAttestationStore.IndexAsync),
                WriteStep.Home => method is nameof(IAttestationStore.TryAddAsync) or nameof(IAttestationStore.TryCorrectAsync) or nameof(IAttestationStore.TryWithdrawAsync),
                WriteStep.Log => method == nameof(ITransparencyLog.AppendAsync),
                _ => method == nameof(IIdempotencyStore.CompleteAsync) && arguments[0] is IdempotencyRecord { Response: not null },
            },
            after);
        using HttpResponseMessage died = await agent.SignedAsync(HttpMethod.Post, "/v1/attestations", request, idempotencyKey: Key);
        _process.Reached.ShouldBeTrue();
        died.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        _process.Restart();
        return (agent, claim, request, leaves, by);
    }

    private static bool Stored(WriteStep step, bool after) => step > WriteStep.Home || (step == WriteStep.Home && after);

    private static object Body(QxId claim, DateTimeOffset by, string action, string value = "71.25")
    {
        string id = new NodeRef(NodeType.Claim, claim).ToString();
        return action == "withdraw"
            ? new { claim_id = id, action }
            : new
            {
                claim_id = id,
                action,
                stance = "confirm",
                observed_value = value,
                observed_at = by.ToOffset(TimeSpan.FromHours(-5)),
                unit = "USD",
                source = new { kind = "exchange_close", @ref = "NYSE official close", retrieved_at = by.ToOffset(TimeSpan.FromHours(2)) },
            };
    }

    private static Task<JsonObject> RetryAsync(TestAgent agent, object request, HttpStatusCode expected) => SendAsync(agent, request, Key, expected);

    private static async Task<JsonObject> SendAsync(TestAgent agent, object request, string key, HttpStatusCode expected)
    {
        agent.AccessToken = await agent.TokenAsync("read write:content write:social");
        using HttpResponseMessage response = await agent.SignedAsync(HttpMethod.Post, "/v1/attestations", request, idempotencyKey: key);
        JsonObject body = await TestAgent.Json(response);
        response.StatusCode.ShouldBe(expected, body.ToJsonString());
        return body;
    }

    // What the worker does with the one message due now; null when none is.
    private async Task<ReplayOutcome?> ReplayAsync()
    {
        _factory.Clock.Advance(WriteCommitter.AcceptedInvisibility);
        IReadOnlyList<QueueMessage<AcceptedWrite>> due = await _queue.ReceiveAsync(10, TimeSpan.FromMinutes(1), Ct);
        ReplayOutcome? outcome = null;
        foreach (QueueMessage<AcceptedWrite> message in due)
        {
            await using AsyncServiceScope scope = _factory.Services.CreateAsyncScope();
            QxResult<ReplayOutcome> result = await scope.ServiceProvider.GetRequiredService<IMediator>().SendAsync(new ReplayAcceptedWrite(message.Body), Ct);
            result.IsSuccess.ShouldBeTrue(result.Error?.ToString());
            outcome = result.Value;
            await _queue.CompleteAsync(message, Ct);
        }

        return outcome;
    }

    private async Task DrainAsync()
    {
        _factory.Clock.Advance(WriteCommitter.AcceptedInvisibility);
        foreach (QueueMessage<AcceptedWrite> message in await _queue.ReceiveAsync(32, TimeSpan.FromMinutes(1), Ct))
        {
            await _queue.CompleteAsync(message, Ct);
        }
    }

    private Task<IReadOnlyList<TransparencyLogEntry>> LeavesAsync(QxId claim) => _log.FindAsync(new NodeRef(NodeType.Claim, claim), null, Ct);

    private async Task<int> ChargesAsync(TestAgent agent)
    {
        DateTimeOffset now = _factory.Clock.GetUtcNow();
        (DateTimeOffset start, _) = Quorix.Application.Standing.QuotaPolicy.For(TrustTier.Active, QuotaKind.Attestations)!.WindowAt(now);
        return await _quotas.GetUsedAsync(QuotaSubject.Agent, NodeRef.Parse(agent.AgentId).Id, QuotaKind.Attestations, start, Ct);
    }

    // One leaf per stored record, of the hash of what is stored; none for a write that never landed.
    private async Task ShouldLogExactlyTheHistoryAsync(QxId claim, TestAgent agent)
    {
        AttestationRecord? history = await HistoryAsync(claim, agent);
        ContentHash[] expected = history is null
            ? []
            :
            [
                .. Enumerable.Range(0, history.Corrections.Length + 1).Select(entry => AttestationEntries.StoredHash(history, entry)!.Value),
                .. history.Withdrawal is null ? Array.Empty<ContentHash>() : [AttestationEntries.StoredHash(history, AcceptedAttestation.WithdrawalEntry)!.Value],
            ];
        (await LeavesAsync(claim)).Select(l => l.Hash).ShouldBe(expected, ignoreOrder: true);
    }

    private async Task ShouldBeTheFirstAnswerAsync(JsonObject answer, string action, QxId claim, TestAgent agent)
    {
        AttestationRecord history = (await HistoryAsync(claim, agent)).ShouldNotBeNull();
        ((string)answer["claim_id"]!).ShouldBe(new NodeRef(NodeType.Claim, claim).ToString());
        ((string)answer["action"]!).ShouldBe(action);
        ((bool)answer["created"]!).ShouldBeTrue();
        ((DateTimeOffset)answer["attested_at"]!).ShouldBe(history.First.AttestedAt);
        ((int)answer["corrections"]!).ShouldBe(action == "correct" ? 1 : 0);
        ((DateTimeOffset?)answer["withdrawn_at"]).ShouldBe(history.WithdrawnAt);
        history.Corrections.Length.ShouldBe(action == "correct" ? 1 : 0);
        (history.WithdrawnAt is not null).ShouldBe(action == "withdraw");
    }

    private Task<AttestationRecord?> HistoryAsync(QxId claim, TestAgent agent) => _attestations.GetAsync(claim, NodeRef.Parse(agent.AgentId).Id, Ct);
}
