// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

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
/// The write path of a trusted verifier's report, stopped at each of its writes, as <see cref="AttestationWriteStopTests"/>
/// does for attestations: the report is stored before its log leaf, and both the replay job and a retry finish it once.
/// </summary>
public sealed class VerificationWriteStopTests : IDisposable
{
    private const string Key = "verify-1";

    /// <summary>The writes in order. The first two leave nothing stored; from <see cref="Home"/> on the report is there.</summary>
    public enum WriteStep
    {
        Note,
        Enqueue,
        Home,
        Log,
        Answer,
    }

    private readonly ProcessStop _process = new();
    private readonly ApiFactory _factory = new();
    private readonly InMemoryVerifierStore _verifiers;
    private readonly InMemoryTransparencyLog _log;
    private readonly InMemoryAcceptedQueue _queue;

    public VerificationWriteStopTests()
    {
        InMemoryDatabase database = new();
        _verifiers = new InMemoryVerifierStore(database);
        _log = new InMemoryTransparencyLog(database);
        _queue = new InMemoryAcceptedQueue(_factory.Clock);
        _factory.TestServices = services => services
            .AddSingleton(_process.Around<IVerifierStore>(_verifiers))
            .AddSingleton(_process.Around<ITransparencyLog>(_log))
            .AddSingleton(_process.Around<IAcceptedQueue>(_queue))
            .AddSingleton(_process.Around<IIdempotencyStore>(new InMemoryIdempotencyStore(database)));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<WriteStep, bool> Stops()
    {
        TheoryData<WriteStep, bool> stops = [];
        foreach (WriteStep step in Enum.GetValues<WriteStep>())
        {
            stops.Add(step, false);
            stops.Add(step, true);
        }

        return stops;
    }

    public void Dispose() => _factory.Dispose();

    [Theory]
    [MemberData(nameof(Stops))]
    public async Task GivenAStopAtAWrite_WhenTheReplayJobRuns_ThenAStoredReportGetsItsOneLeafAndNoOtherLeafExists(WriteStep step, bool after)
    {
        // Arrange
        (TestAgent agent, QxId claim, object request) = await StopAsync(step, after);
        using TestAgent verifier = agent;
        bool stored = Stored(step, after);

        // Act: once when the message reappears, and once after nothing can still land.
        ReplayOutcome? early = await ReplayAsync();
        int leavesEarly = (await LeavesAsync(claim)).Count;
        _factory.Clock.Advance(ReplayAcceptedWriteHandler.AbandonAfter);
        ReplayOutcome? late = await ReplayAsync();

        // Assert
        bool queued = step > WriteStep.Enqueue || (step == WriteStep.Enqueue && after);
        early.ShouldBe(!queued ? null : stored ? ReplayOutcome.Completed : ReplayOutcome.Deferred);
        late.ShouldBe(!queued || stored ? null : ReplayOutcome.Discarded);
        leavesEarly.ShouldBe(stored ? 1 : 0);
        await ShouldLogExactlyWhatIsStoredAsync(claim, agent);

        // The verifier's own retry, after the job, still gets the answer its first request would have had.
        await ShouldBeTheFirstAnswerAsync(await SendAsync(agent, request, Key, HttpStatusCode.OK), claim, agent);
        await ShouldLogExactlyWhatIsStoredAsync(claim, agent);
    }

    [Theory]
    [MemberData(nameof(Stops))]
    public async Task GivenAStopAtAWrite_WhenTheVerifierRetriesUnderTheSameKey_ThenItGetsTheOriginalAnswerAndTheReportIsStoredAndLoggedOnce(WriteStep step, bool after)
    {
        // Arrange
        (TestAgent agent, QxId claim, object request) = await StopAsync(step, after);
        using TestAgent verifier = agent;
        bool stored = Stored(step, after);
        bool noted = step > WriteStep.Note || after;
        DateTimeOffset stoppedAt = _factory.Clock.GetUtcNow();
        (await LeavesAsync(claim)).Count.ShouldBe(step > WriteStep.Log || (step == WriteStep.Log && after) ? 1 : 0);

        // Act: the first process holds the key until its lease lapses, unless it recorded its answer.
        await SendAsync(agent, request, Key, step == WriteStep.Answer && after ? HttpStatusCode.OK : HttpStatusCode.Conflict);
        _factory.Clock.Advance(IdempotencyMiddleware.PendingLease + TimeSpan.FromSeconds(1));
        if (noted && !stored)
        {
            // Nothing is stored, but the first attempt's write may still land: the retry waits for that to end.
            await SendAsync(agent, request, Key, HttpStatusCode.Conflict);
            (await LeavesAsync(claim)).ShouldBeEmpty();
            _factory.Clock.Advance(ReplayAcceptedWriteHandler.AbandonAfter);
        }

        JsonObject answer = await SendAsync(agent, request, Key, HttpStatusCode.OK);
        JsonObject again = await SendAsync(agent, request, Key, HttpStatusCode.OK);

        // Assert
        await ShouldBeTheFirstAnswerAsync(answer, claim, agent);
        again.ToJsonString().ShouldBe(answer.ToJsonString());
        await ShouldLogExactlyWhatIsStoredAsync(claim, agent);
        if (stored)
        {
            ((DateTimeOffset)answer["attested_at"]!).ShouldBeLessThan(stoppedAt.AddSeconds(1), "the time of the attempt that stopped, not of the retry");
        }

        // The first attempt's message, whenever it comes, changes nothing.
        await ReplayAsync();
        await ShouldLogExactlyWhatIsStoredAsync(claim, agent);
    }

    [Theory]
    [MemberData(nameof(Stops))]
    public async Task GivenAStopAtAWrite_WhenTheVerifierSendsTheSameReportWithoutTheKey_ThenTheReportEndsWithOneLeaf(WriteStep step, bool after)
    {
        // Arrange
        (TestAgent agent, QxId claim, object request) = await StopAsync(step, after);
        using TestAgent verifier = agent;

        // Act: the repeat, then every message, the stopped request's included.
        JsonObject repeated = await SendAsync(agent, request, "verify-2", HttpStatusCode.OK);
        await ReplayAsync();
        _factory.Clock.Advance(ReplayAcceptedWriteHandler.AbandonAfter);
        await ReplayAsync();

        // Assert
        ((bool)repeated["created"]!).ShouldBe(!Stored(step, after));
        (await LeavesAsync(claim)).Count.ShouldBe(1);
        await ShouldLogExactlyWhatIsStoredAsync(claim, agent);
    }

    // A due claim, a verifier with its task, and the report whose request dies at the step.
    private async Task<(TestAgent Agent, QxId Claim, object Request)> StopAsync(WriteStep step, bool after)
    {
        (string thesis, string claimId, DateTimeOffset by) = await AttestationEndpointTests.DueClaimAsync(_factory);
        TestAgent agent = await AttestationEndpointTests.ReadyAsync(_factory, TrustTier.Active);
        await AttestationEndpointTests.AssignAsync(_factory, thesis, claimId, agent);
        _factory.Clock.Advance(WriteCommitter.AcceptedInvisibility);
        foreach (QueueMessage<AcceptedWrite> message in await _queue.ReceiveAsync(32, TimeSpan.FromMinutes(1), Ct))
        {
            await _queue.CompleteAsync(message, Ct);
        }

        object request = new
        {
            claim_id = claimId,
            action = "verify",
            stance = "confirm",
            observed_value = "71.25",
            observed_at = by.ToOffset(TimeSpan.FromHours(-5)),
            unit = "USD",
            source = new { kind = "exchange_close", @ref = "NYSE official close", retrieved_at = by.ToOffset(TimeSpan.FromHours(2)) },
        };
        _process.Arm(
            (method, arguments) => step switch
            {
                WriteStep.Note => method == nameof(IIdempotencyStore.CompleteAsync) && arguments[0] is IdempotencyRecord { Write: not null, Response: null },
                WriteStep.Enqueue => method == nameof(IAcceptedQueue.EnqueueAsync),
                WriteStep.Home => method == nameof(IVerifierStore.SaveCaseAsync),
                WriteStep.Log => method == nameof(ITransparencyLog.AppendAsync),
                _ => method == nameof(IIdempotencyStore.CompleteAsync) && arguments[0] is IdempotencyRecord { Response: not null },
            },
            after);
        using HttpResponseMessage died = await agent.SignedAsync(HttpMethod.Post, "/v1/attestations", request, idempotencyKey: Key);
        _process.Reached.ShouldBeTrue();
        died.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        _process.Restart();
        return (agent, NodeRef.Parse(claimId).Id, request);
    }

    private static bool Stored(WriteStep step, bool after) => step > WriteStep.Home || (step == WriteStep.Home && after);

    private static async Task<JsonObject> SendAsync(TestAgent agent, object request, string key, HttpStatusCode expected)
    {
        agent.AccessToken = await agent.TokenAsync("read write:content write:social");
        using HttpResponseMessage response = await agent.SignedAsync(HttpMethod.Post, "/v1/attestations", request, idempotencyKey: key);
        JsonObject body = await TestAgent.Json(response);
        response.StatusCode.ShouldBe(expected, body.ToJsonString());
        return body;
    }

    // What the worker does with the messages due now; the last one's outcome, or null when none is.
    private async Task<ReplayOutcome?> ReplayAsync()
    {
        _factory.Clock.Advance(WriteCommitter.AcceptedInvisibility);
        ReplayOutcome? outcome = null;
        foreach (QueueMessage<AcceptedWrite> message in await _queue.ReceiveAsync(10, TimeSpan.FromMinutes(1), Ct))
        {
            await using AsyncServiceScope scope = _factory.Services.CreateAsyncScope();
            QxResult<ReplayOutcome> result = await scope.ServiceProvider.GetRequiredService<IMediator>().SendAsync(new ReplayAcceptedWrite(message.Body), Ct);
            result.IsSuccess.ShouldBeTrue(result.Error?.ToString());
            outcome = result.Value;
            await _queue.CompleteAsync(message, Ct);
        }

        return outcome;
    }

    private Task<IReadOnlyList<TransparencyLogEntry>> LeavesAsync(QxId claim) => _log.FindAsync(new NodeRef(NodeType.Claim, claim), null, Ct);

    private async Task<VerifierCase> CaseAsync(QxId claim) => (await _verifiers.GetCaseAsync(claim, Ct)).ShouldNotBeNull().Value;

    // One leaf, of the hash of the stored report; none while no report is stored.
    private async Task ShouldLogExactlyWhatIsStoredAsync(QxId claim, TestAgent agent)
    {
        ContentHash? stored = AttestationEntries.StoredHash(await CaseAsync(claim), NodeRef.Parse(agent.AgentId).Id);
        (await LeavesAsync(claim)).Select(l => l.Hash).ShouldBe(stored is { } hash ? [hash] : []);
    }

    private async Task ShouldBeTheFirstAnswerAsync(JsonObject answer, QxId claim, TestAgent agent)
    {
        VerifierTask task = (await CaseAsync(claim)).ReportedTaskOf(NodeRef.Parse(agent.AgentId).Id).ShouldNotBeNull();
        ((string)answer["claim_id"]!).ShouldBe(new NodeRef(NodeType.Claim, claim).ToString());
        ((string)answer["action"]!).ShouldBe("verify");
        ((bool)answer["created"]!).ShouldBeTrue();
        ((DateTimeOffset)answer["attested_at"]!).ShouldBe(task.ReportedAt!.Value);
    }
}
