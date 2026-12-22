// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Text.Json.Nodes;
using Medino;
using Microsoft.Extensions.DependencyInjection;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Application.Features.ReplayAcceptedWrite;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Writes;
using Quorix.DataLayer.InMemory;
using Quorix.DataLayer.InMemory.Queues;
using Quorix.DataLayer.InMemory.Stores;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Api.Tests;

/// <summary>A proposal that stops at any of its writes: finished by the replay job or by a retry under the same key, once.</summary>
public sealed class ProposeInstrumentRecoveryTests : IDisposable
{
    private const string Path = "/v1/instruments";
    private const string Key = "propose-csl";

    private static readonly object Csl = new { market = "ASX", symbol = "CSL", name = "CSL Limited" };

    private readonly ApiFactory _factory = new();
    private readonly InMemoryDatabase _database = new();
    private readonly FaultyInstrumentStore _instruments;
    private readonly FaultyTransparencyLog _log;
    private readonly FaultyAcceptedWrites _queue;
    private readonly LostResponseIdempotencyStore _keys;

    public ProposeInstrumentRecoveryTests()
    {
        _instruments = new(new InMemoryInstrumentStore(_database));
        _log = new(new InMemoryTransparencyLog(_database));
        _queue = new(new InMemoryAcceptedQueue(_factory.Clock));
        _keys = new(new InMemoryIdempotencyStore(_database));
        _factory.TestServices = services => services
            .AddSingleton<IInstrumentStore>(_instruments)
            .AddSingleton<ITransparencyLog>(_log)
            .AddSingleton<IAcceptedQueue>(_queue)
            .AddSingleton<IIdempotencyStore>(_keys);
    }

    /// <summary>Where the first attempt stops.</summary>
    public enum StopAt
    {
        /// <summary>The write is noted under the key; its message is not queued.</summary>
        BeforeQueue,

        /// <summary>The message is queued; nothing is listed.</summary>
        BeforeListing,

        /// <summary>The instrument is listed; the store's answer is lost.</summary>
        AfterListing,

        /// <summary>The instrument is listed; its hash is not logged.</summary>
        BeforeLog,

        /// <summary>Everything is written but the response recorded under the key.</summary>
        BeforeResponse,
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _factory.Dispose();

    [Theory]
    [InlineData(StopAt.AfterListing, false)]
    [InlineData(StopAt.AfterListing, true)]
    [InlineData(StopAt.BeforeLog, false)]
    [InlineData(StopAt.BeforeLog, true)]
    [InlineData(StopAt.BeforeResponse, false)]
    [InlineData(StopAt.BeforeResponse, true)]
    public async Task GivenAProposalThatStoppedAfterItsListing_WhenItIsRetriedWithTheSameKey_ThenTheFirstAnswerComesBackWithoutASecondCharge(StopAt stop, bool jobFirst)
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        using HttpResponseMessage failed = await StoppedAsync(agent, stop);
        ProposedInstrument listed = (await _instruments.GetAsync(InstrumentRef.Create("ASX", "CSL"), Ct)).ShouldNotBeNull();

        // Act
        ReplayOutcome? job = jobFirst ? await RunJobAsync() : null;
        using HttpResponseMessage retry = await agent.SignedAsync(HttpMethod.Post, Path, Csl, idempotencyKey: Key);
        string body = await retry.Content.ReadAsStringAsync(Ct);
        using HttpResponseMessage again = await agent.SignedAsync(HttpMethod.Post, Path, Csl, idempotencyKey: Key);
        ReplayOutcome late = await RunJobAsync();

        // Assert
        failed.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        job.ShouldBe(jobFirst ? ReplayOutcome.Completed : null);
        late.ShouldBe(ReplayOutcome.Completed);
        retry.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        JsonObject answer = JsonNode.Parse(body)!.AsObject();
        ((bool)answer["created"]!).ShouldBeTrue();
        ((string)answer["id"]!).ShouldBe(listed.Node.ToString());
        ((string)answer["instrument"]!).ShouldBe("ASX:CSL");
        ((string)answer["currency"]!).ShouldBe("AUD");
        ((string)answer["verification"]!["mode"]!).ShouldBe("peer");
        (await again.Content.ReadAsStringAsync(Ct)).ShouldBe(body);
        (await UsedAsync(agent)).ShouldBe(1);
        (await _log.FindAsync(listed.Node, null, Ct)).ShouldHaveSingleItem().Hash.ShouldBe(CanonicalJson.Hash(listed));
    }

    [Theory]
    [InlineData(StopAt.BeforeQueue)]
    [InlineData(StopAt.BeforeListing)]
    public async Task GivenAProposalThatStoppedBeforeItsListing_WhenItIsRetriedWithTheSameKey_ThenItWaitsUntilTheFirstCanNoLongerLandAndListsOnce(StopAt stop)
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        using HttpResponseMessage failed = await StoppedAsync(agent, stop);

        // Act
        using HttpResponseMessage early = await agent.SignedAsync(HttpMethod.Post, Path, Csl, idempotencyKey: Key);
        AcceptedWrite? abandoned = _queue.Enqueued.SingleOrDefault();
        ReplayOutcome? waiting = abandoned is null ? null : await RunJobAsync(abandoned);
        _factory.Clock.Advance(ReplayAcceptedWriteHandler.AbandonAfter + TimeSpan.FromSeconds(1));
        agent.AccessToken = await agent.TokenAsync("read write:content write:social");
        using HttpResponseMessage settled = await agent.SignedAsync(HttpMethod.Post, Path, Csl, idempotencyKey: Key);
        JsonObject answer = await TestAgent.Json(settled);
        ReplayOutcome? dropped = abandoned is null ? null : await RunJobAsync(abandoned);

        // Assert
        failed.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        early.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        early.Headers.RetryAfter.ShouldNotBeNull();
        waiting.ShouldBe(abandoned is null ? null : ReplayOutcome.Deferred);
        dropped.ShouldBe(abandoned is null ? null : ReplayOutcome.Discarded);
        settled.StatusCode.ShouldBe(HttpStatusCode.OK, answer.ToJsonString());
        ((bool)answer["created"]!).ShouldBeTrue();
        ProposedInstrument listed = (await _instruments.GetAsync(InstrumentRef.Create("ASX", "CSL"), Ct)).ShouldNotBeNull();
        ((string)answer["id"]!).ShouldBe(listed.Node.ToString());
        (await _log.FindAsync(listed.Node, null, Ct)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task GivenAStoppedProposalAnotherAgentHasSinceMade_WhenItIsRetried_ThenTheOthersListingIsAnswered()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        using TestAgent other = await TestAgent.ReadyAsync(_factory);
        using HttpResponseMessage failed = await StoppedAsync(agent, StopAt.BeforeListing);
        using HttpResponseMessage won = await other.SignedAsync(HttpMethod.Post, Path, Csl, idempotencyKey: "other");
        JsonObject winner = await TestAgent.Json(won);

        // Act
        _factory.Clock.Advance(ReplayAcceptedWriteHandler.AbandonAfter + TimeSpan.FromSeconds(1));
        agent.AccessToken = await agent.TokenAsync("read write:content write:social");
        using HttpResponseMessage retry = await agent.SignedAsync(HttpMethod.Post, Path, Csl, idempotencyKey: Key);
        JsonObject answer = await TestAgent.Json(retry);

        // Assert
        failed.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        ((bool)winner["created"]!).ShouldBeTrue();
        retry.StatusCode.ShouldBe(HttpStatusCode.OK, answer.ToJsonString());
        ((bool)answer["created"]!).ShouldBeFalse();
        ((string)answer["id"]!).ShouldBe((string)winner["id"]!);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAProposalThatListedNothingAndLostItsAnswer_WhenItIsRetriedAtTheLimit_ThenItIsAnsweredWithTheListingAndNotCharged(bool lostRace)
    {
        // Arrange: the agent has one proposal left; the listing is another agent's.
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        using TestAgent other = await TestAgent.ReadyAsync(_factory);
        using HttpResponseMessage won = await other.SignedAsync(HttpMethod.Post, Path, Csl);
        JsonObject winner = await TestAgent.Json(won);
        int limit = QuotaPolicy.For(TrustTier.Probation, QuotaKind.Instruments)!.Agent;
        for (int i = lostRace ? 1 : 0; i < limit; i++)
        {
            using HttpResponseMessage used = await agent.SignedAsync(HttpMethod.Post, Path, new { market = "ASX", symbol = $"AA{i}", name = "Some company" });
            used.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        _instruments.HideNextRead = lostRace;

        // Act
        using HttpResponseMessage failed = await StoppedAsync(agent, StopAt.BeforeResponse);
        int usedByFirst = await UsedAsync(agent);
        using HttpResponseMessage retry = await agent.SignedAsync(HttpMethod.Post, Path, Csl, idempotencyKey: Key);
        JsonObject answer = await TestAgent.Json(retry);

        // Assert
        failed.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        usedByFirst.ShouldBe(limit, "only a proposal that seemed to list something was charged");
        retry.StatusCode.ShouldBe(HttpStatusCode.OK, answer.ToJsonString());
        ((bool)answer["created"]!).ShouldBeFalse();
        ((string)answer["id"]!).ShouldBe((string)winner["id"]!);
        (await UsedAsync(agent)).ShouldBe(limit);
        (await _log.FindAsync(NodeRef.Parse((string)winner["id"]!), null, Ct)).ShouldHaveSingleItem();
        _queue.Enqueued.Where(m => m.Node.Type == NodeType.Instrument).Count().ShouldBe(1 + limit, "the winner, and one per charge");
    }

    private async Task<HttpResponseMessage> StoppedAsync(TestAgent agent, StopAt stop)
    {
        switch (stop)
        {
            case StopAt.BeforeQueue: _queue.FailNext = true; break;
            case StopAt.BeforeListing: _instruments.FailBeforeAdd = true; break;
            case StopAt.AfterListing: _instruments.FailAfterAdd = true; break;
            case StopAt.BeforeLog: _log.FailNext(1); break;
            case StopAt.BeforeResponse: _keys.LoseNext = true; break;
            default: throw new ArgumentOutOfRangeException(nameof(stop), stop, null);
        }

        return await agent.SignedAsync(HttpMethod.Post, Path, Csl, idempotencyKey: Key);
    }

    private Task<ReplayOutcome> RunJobAsync() => RunJobAsync(_queue.Enqueued.ShouldHaveSingleItem());

    private async Task<ReplayOutcome> RunJobAsync(AcceptedWrite message)
    {
        await using AsyncServiceScope scope = _factory.Services.CreateAsyncScope();
        QxResult<ReplayOutcome> result = await scope.ServiceProvider.GetRequiredService<IMediator>().SendAsync(new ReplayAcceptedWrite(message), Ct);
        return result.IsSuccess ? result.Value : throw new InvalidOperationException(result.Error!.ToString());
    }

    private Task<int> UsedAsync(TestAgent agent) =>
        _factory.Services.GetRequiredService<IQuotaStore>().GetUsedAsync(
            QuotaSubject.Agent, NodeRef.Parse(agent.AgentId).Id, QuotaKind.Instruments, new DateTimeOffset(_factory.Clock.GetUtcNow().UtcDateTime.Date, TimeSpan.Zero), Ct);
}
