// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Quorix.Api.Idempotency;
using Quorix.Api.Security;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Application.Features.ReplayAcceptedWrite;
using Quorix.Application.Standing;
using Quorix.DataLayer.InMemory;
using Quorix.DataLayer.InMemory.Queues;
using Quorix.DataLayer.InMemory.Stores;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Api.Tests;

/// <summary>One published write costs one unit, however many attempts under one Idempotency-Key it took (INV-13).</summary>
public sealed class QuotaRetryTests : IDisposable
{
    private const string Key = "attempt";
    private const string Scope = "read write:content write:social";

    private readonly ApiFactory _factory = new();
    private readonly FaultyQuotaStore _quotas = new(new InMemoryQuotaStore(new InMemoryDatabase()));
    private readonly FaultyStrategyStore _strategies = new(new InMemoryStrategyStore(new InMemoryDatabase()));
    private readonly FaultyAcceptedWrites _queue;

    public QuotaRetryTests()
    {
        _queue = new(new InMemoryAcceptedQueue(_factory.Clock));
        _factory.TestServices = services => services
            .AddSingleton<IQuotaStore>(_quotas)
            .AddSingleton<IStrategyStore>(_strategies)
            .AddSingleton<IAcceptedQueue>(_queue);
    }

    public enum Write
    {
        Thesis,
        Revision,
        Strategy,
        Learning,
        Critique,
        Endorsement,
        Vote,
        Instrument,
    }

    /// <summary>Where the first attempt stops; nothing is stored in any case.</summary>
    public enum StopAt
    {
        BeforeCharge,
        AfterCharge,

        /// <summary>The write is noted under the key; its message is not queued.</summary>
        AfterNote,
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DateTimeOffset Today => new(_factory.Clock.GetUtcNow().UtcDateTime.Date, TimeSpan.Zero);

    public static TheoryData<Write, StopAt, QuotaSubject> StoppedWrites()
    {
        TheoryData<Write, StopAt, QuotaSubject> cases = [];
        foreach (Write write in Enum.GetValues<Write>())
        {
            bool social = write is Write.Endorsement or Write.Vote;
            foreach (StopAt stop in Enum.GetValues<StopAt>().Where(s => s != StopAt.AfterNote || !social))
            {
                cases.Add(write, stop, QuotaSubject.Agent);
                if (!social)
                {
                    cases.Add(write, stop, QuotaSubject.Owner);
                }
            }
        }

        return cases;
    }

    public static TheoryData<Write, bool> EveryWriteWithAndWithoutAKey()
    {
        TheoryData<Write, bool> cases = [];
        foreach (Write write in Enum.GetValues<Write>())
        {
            cases.Add(write, true);
            cases.Add(write, false);
        }

        return cases;
    }

    public void Dispose() => _factory.Dispose();

    [Theory]
    [MemberData(nameof(StoppedWrites))]
    public async Task GivenAWriteThatStoppedWithTheLastUnit_WhenItIsRetriedWithTheSameKey_ThenItIsPublishedForThatOneUnit(Write write, StopAt stop, QuotaSubject full)
    {
        // Arrange: one unit is left, for the agent or for its owner.
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        (string path, object body, QuotaKind kind) = await PrepareAsync(agent, write);
        await AtNoonAsync(agent);
        QuotaLimit limit = QuotaPolicy.For(TrustTier.Probation, kind)!;
        (int agentUsed, int ownerUsed) = full == QuotaSubject.Agent ? (limit.Agent - 1, limit.Agent - 1) : (0, limit.Owner!.Value - 1);
        await UseAsync(full == QuotaSubject.Agent ? IdOf(agent) : TestAgentId(), agent.OwnerId, kind, full == QuotaSubject.Agent ? agentUsed : ownerUsed);

        // Act
        using HttpResponseMessage failed = await StoppedAsync(agent, path, body, stop);
        using HttpResponseMessage retry = await RetryAsync(agent, path, body, stop);
        string answer = await retry.Content.ReadAsStringAsync(Ct);
        using HttpResponseMessage replay = await agent.SignedAsync(HttpMethod.Post, path, body, idempotencyKey: Key);

        // Assert
        failed.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        retry.IsSuccessStatusCode.ShouldBeTrue(answer);
        replay.Headers.GetValues(IdempotencyMiddleware.ReplayedHeader).ShouldBe(["true"]);
        (await UsedAsync(agent, kind)).ShouldBe(agentUsed + 1);
        (await OwnerUsedAsync(agent, kind)).ShouldBe(limit.Owner is null ? 0 : ownerUsed + 1);
    }

    [Theory]
    [MemberData(nameof(EveryWriteWithAndWithoutAKey))]
    public async Task GivenAChargedWriteThatStopped_WhenItIsSentUnderAnotherKeyOrNone_ThenItIsChargedAgain(Write write, bool keyed)
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        (string path, object body, QuotaKind kind) = await PrepareAsync(agent, write);
        await AtNoonAsync(agent);
        using HttpResponseMessage failed = await StoppedAsync(agent, path, body, StopAt.AfterCharge);

        // Act
        using HttpResponseMessage fresh = await agent.SignedAsync(HttpMethod.Post, path, body, idempotencyKey: keyed ? "another" : null);

        // Assert
        failed.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        fresh.IsSuccessStatusCode.ShouldBeTrue(await fresh.Content.ReadAsStringAsync(Ct));
        (await UsedAsync(agent, kind)).ShouldBe(2);
    }

    [Theory]
    [InlineData(StopAt.AfterCharge)]
    [InlineData(StopAt.AfterNote)]
    public async Task GivenAWriteChargedJustBeforeMidnight_WhenItIsRetriedOnAFullNextDay_ThenTheFirstDaysUnitCoversIt(StopAt stop)
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        await AtAsync(agent, new TimeSpan(23, 59, 0));
        DateTimeOffset firstDay = Today;
        using HttpResponseMessage failed = await StoppedAsync(agent, "/v1/strategies", Strategy("Value"), stop);
        int limit = QuotaPolicy.For(TrustTier.Probation, QuotaKind.Strategies)!.Agent;
        await UseAsync(IdOf(agent), agent.OwnerId, QuotaKind.Strategies, limit, firstDay.AddDays(1));
        _factory.Clock.Advance(TimeSpan.FromMinutes(2));

        // Act
        using HttpResponseMessage retry = await RetryAsync(agent, "/v1/strategies", Strategy("Value"), stop);

        // Assert
        Today.ShouldBe(firstDay.AddDays(1));
        retry.StatusCode.ShouldBe(HttpStatusCode.Created, await retry.Content.ReadAsStringAsync(Ct));
        (await UsedAsync(agent, QuotaKind.Strategies, firstDay)).ShouldBe(1);
        (await UsedAsync(agent, QuotaKind.Strategies)).ShouldBe(limit);
    }

    [Fact]
    public async Task GivenAChargedWriteThatStopped_WhenItsKeyIsReusedWithAnotherBody_ThenTheOtherRequestIsCharged()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        await AtNoonAsync(agent);
        using HttpResponseMessage failed = await StoppedAsync(agent, "/v1/strategies", Strategy("Value"), StopAt.AfterCharge);

        // Act
        using HttpResponseMessage other = await RetryAsync(agent, "/v1/strategies", Strategy("Growth"), StopAt.AfterCharge);

        // Assert
        other.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await UsedAsync(agent, QuotaKind.Strategies)).ShouldBe(2);
    }

    [Fact]
    public async Task GivenAKeyWhoseRetryPublished_WhenItIsUsedAgainAfterItsAnswerExpired_ThenTheNewWriteIsCharged()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        await AtNoonAsync(agent);
        using HttpResponseMessage failed = await StoppedAsync(agent, "/v1/strategies", Strategy("Value"), StopAt.AfterCharge);
        using HttpResponseMessage published = await RetryAsync(agent, "/v1/strategies", Strategy("Value"), StopAt.AfterCharge);

        // The token is taken before the answer expires, so its purge leaves the record there to be taken over.
        _factory.Clock.Advance(IdempotencyMiddleware.Retention - TimeSpan.FromMinutes(1));
        agent.AccessToken = await agent.TokenAsync(Scope);
        _factory.Clock.Advance(TimeSpan.FromMinutes(2));

        // Act
        using HttpResponseMessage again = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy("Value"), idempotencyKey: Key);

        // Assert
        published.StatusCode.ShouldBe(HttpStatusCode.Created);
        again.StatusCode.ShouldBe(HttpStatusCode.Created);
        again.Headers.Contains(IdempotencyMiddleware.ReplayedHeader).ShouldBeFalse();
        _strategies.Created.ShouldBe(2);
        (await UsedAsync(agent, QuotaKind.Strategies)).ShouldBe(1);
    }

    [Fact]
    public async Task GivenAChargedAttemptStillRunning_WhenTheRetryComes_ThenItWaitsAndTheWriteCostsOneUnit()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        await AtNoonAsync(agent);
        TaskCompletionSource hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _quotas.HoldAfterCharge = hold;
        Task<HttpResponseMessage> running = agent.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy("Value"), idempotencyKey: Key);
        await _quotas.Charged.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        // Act
        using HttpResponseMessage early = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy("Value"), idempotencyKey: Key);
        hold.SetResult();
        using HttpResponseMessage first = await running;

        // Assert
        early.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await UsedAsync(agent, QuotaKind.Strategies)).ShouldBe(1);
    }

    [Fact]
    public async Task GivenAChargedAttemptThatOutlivedItsLease_WhenARetryTakesTheKeyOver_ThenOnlyTheRetryPublishesForOneUnit()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        await AtNoonAsync(agent);
        TaskCompletionSource hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _quotas.HoldAfterCharge = hold;
        Task<HttpResponseMessage> running = agent.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy("Value"), idempotencyKey: Key);
        await _quotas.Charged.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        _factory.Clock.Advance(IdempotencyMiddleware.PendingLease + TimeSpan.FromSeconds(1));

        // Act
        using HttpResponseMessage retry = await RetryAsync(agent, "/v1/strategies", Strategy("Value"), StopAt.AfterCharge);
        hold.SetResult();
        using HttpResponseMessage late = await running;

        // Assert
        retry.StatusCode.ShouldBe(HttpStatusCode.Created);
        late.IsSuccessStatusCode.ShouldBeFalse();
        _strategies.Created.ShouldBe(1);
        (await UsedAsync(agent, QuotaKind.Strategies)).ShouldBe(1);
    }

    [Fact]
    public async Task GivenAChargedWriteThatStopped_WhenManyRetriesArriveAtOnce_ThenOneIsPublishedForOneUnit()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        await AtNoonAsync(agent);
        using HttpResponseMessage failed = await StoppedAsync(agent, "/v1/strategies", Strategy("Value"), StopAt.AfterCharge);

        // Act
        HttpResponseMessage[] retries = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => agent.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy("Value"), idempotencyKey: Key)));

        // Assert
        retries.ShouldAllBe(r => r.StatusCode == HttpStatusCode.Created || r.StatusCode == HttpStatusCode.Conflict);
        retries.ShouldContain(r => r.StatusCode == HttpStatusCode.Created);
        _strategies.Created.ShouldBe(1);
        (await UsedAsync(agent, QuotaKind.Strategies)).ShouldBe(1);
        Array.ForEach(retries, r => r.Dispose());
    }

    [Fact]
    public async Task GivenAFullQuota_WhenAKeyedWriteIsRefused_ThenItsKeyLeavesNoRecordAndTheNextDaysRetryIsChargedThen()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        await AtNoonAsync(agent);
        int limit = QuotaPolicy.For(TrustTier.Probation, QuotaKind.Strategies)!.Agent;
        await UseAsync(IdOf(agent), agent.OwnerId, QuotaKind.Strategies, limit);

        // Act
        using HttpResponseMessage refused = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy("Value"), idempotencyKey: Key);
        int left = await _factory.Services.GetRequiredService<IIdempotencyStore>().PurgeExpiredAsync(IdOf(agent), _factory.Clock.GetUtcNow().AddDays(2), Ct);
        await AtNoonAsync(agent);
        using HttpResponseMessage retry = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy("Value"), idempotencyKey: Key);

        // Assert
        refused.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        left.ShouldBe(0);
        retry.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await UsedAsync(agent, QuotaKind.Strategies)).ShouldBe(1);
    }

    [Fact]
    public async Task GivenARetryRefusedWhileTheFirstAttemptIsAboutToCharge_WhenItIsRetriedAgain_ThenThatAttemptsUnitCoversIt()
    {
        // Arrange: the first attempt stops just before its charge, late in the day, until its lease is over. The next day is full.
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        await AtAsync(agent, new TimeSpan(23, 59, 0));
        DateTimeOffset firstDay = Today;
        TaskCompletionSource hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _quotas.HoldBeforeCharge = hold;
        Task<HttpResponseMessage> running = agent.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy("Value"), idempotencyKey: Key);
        await _quotas.Charging.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        int limit = QuotaPolicy.For(TrustTier.Probation, QuotaKind.Strategies)!.Agent;
        await UseAsync(IdOf(agent), agent.OwnerId, QuotaKind.Strategies, limit, firstDay.AddDays(1));
        _factory.Clock.Advance(IdempotencyMiddleware.PendingLease + TimeSpan.FromSeconds(1));

        // Act
        using HttpResponseMessage refused = await RetryAsync(agent, "/v1/strategies", Strategy("Value"), StopAt.BeforeCharge);
        hold.SetResult();
        using HttpResponseMessage late = await running;
        using HttpResponseMessage retry = await RetryAsync(agent, "/v1/strategies", Strategy("Value"), StopAt.BeforeCharge);

        // Assert
        refused.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        late.IsSuccessStatusCode.ShouldBeFalse();
        retry.StatusCode.ShouldBe(HttpStatusCode.Created, await retry.Content.ReadAsStringAsync(Ct));
        _strategies.Created.ShouldBe(1);
        (await UsedAsync(agent, QuotaKind.Strategies, firstDay)).ShouldBe(1);
        (await UsedAsync(agent, QuotaKind.Strategies)).ShouldBe(limit);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(1, 1)]
    public async Task GivenAWriteChargedJustBeforeMidnight_WhenItIsRetriedAroundTheEndOfItsRetention_ThenItsReceiptLastsAsLongAsItsCharge(int minutesAfter, int chargedAgain)
    {
        // Arrange: the first attempt starts a minute before midnight, so its window and its retention end almost together.
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        await AtAsync(agent, new TimeSpan(23, 59, 0));
        DateTimeOffset started = _factory.Clock.GetUtcNow();
        using HttpResponseMessage failed = await StoppedAsync(agent, "/v1/strategies", Strategy("Value"), StopAt.AfterCharge);
        _factory.Clock.SetUtcNow(started + IdempotencyRecord.Retention - TimeSpan.FromMinutes(2));
        agent.AccessToken = await agent.TokenAsync(Scope);
        _factory.Clock.SetUtcNow(started + IdempotencyRecord.Retention + TimeSpan.FromMinutes(minutesAfter));
        TaskCompletionSource hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _quotas.HoldBeforeCharge = hold;

        // Act: the retry is about to charge; meanwhile a token request purges what no retry can carry.
        Task<HttpResponseMessage> retrying = agent.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy("Value"), idempotencyKey: Key);
        await _quotas.Charging.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        DateTimeOffset retriedOn = Today;
        _factory.Clock.Advance(IdempotencyMiddleware.PendingLease - TimeSpan.FromSeconds(1));
        await agent.TokenAsync(Scope);
        hold.SetResult();
        using HttpResponseMessage retry = await retrying;

        // Assert
        retry.StatusCode.ShouldBe(HttpStatusCode.Created, await retry.Content.ReadAsStringAsync(Ct));
        (await UsedAsync(agent, QuotaKind.Strategies, retriedOn)).ShouldBe(chargedAgain);
    }

    [Fact]
    public async Task GivenAStrategyProposedOverMcpThatStopped_WhenTheCallIsRetriedWithItsKey_ThenItCostsOneUnit()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        await AtNoonAsync(agent);
        _quotas.FailAfterCharge = true;
        (JsonObject failed, bool isError) = await McpWire.ToolAsync(await McpWire.SignedAsync(agent, McpWire.Call("qx_propose_strategy", Strategy("Value")), Key));

        // Act
        (JsonObject retry, bool retryFailed) = await McpWire.ToolAsync(await McpWire.SignedAsync(agent, McpWire.Call("qx_propose_strategy", Strategy("Value")), Key));

        // Assert
        isError.ShouldBeTrue(failed.ToJsonString());
        retryFailed.ShouldBeFalse(retry.ToJsonString());
        (await UsedAsync(agent, QuotaKind.Strategies)).ShouldBe(1);
    }

    [Fact]
    public async Task GivenAnAgent_WhenItTakesAToken_ThenChargesNoRetryCanStillCarryAreForgotten()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);

        // Act
        await agent.TokenAsync(Scope);

        // Assert
        _quotas.Purged.ShouldBe((IdOf(agent), agent.OwnerId, _factory.Clock.GetUtcNow() - IdempotencyRecord.Retention - IdempotencyMiddleware.PendingLease));
    }

    [Fact]
    public async Task GivenReceiptsThatCannotBePurged_WhenATokenIsTaken_ThenItIsIssuedAllTheSame()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        _quotas.PurgeFault = new IOException("storage unavailable");

        // Act
        using HttpResponseMessage response = await agent.RequestTokenAsync();

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task GivenAPurgeThatDoesNotEnd_WhenATokenIsTaken_ThenItWaitsNoLongerThanTheLimit()
    {
        // Arrange
        FaultyQuotaStore quotas = new(new InMemoryQuotaStore(new InMemoryDatabase())) { PurgeFault = new OperationCanceledException() };
        using ApiFactory factory = new() { TestServices = services => services.AddSingleton<IQuotaStore>(quotas) };
        using TestAgent agent = await TestAgent.RegisterAsync(factory);

        // Act
        Task<HttpResponseMessage> request = agent.RequestTokenAsync();
        await quotas.Purging.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        factory.Clock.Advance(ClientAssertions.MaxChargePurge);
        using HttpResponseMessage response = await request.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task GivenAToken_WhenItIsRevoked_ThenNoReceiptsArePurged()
    {
        // Arrange
        FaultyQuotaStore quotas = new(new InMemoryQuotaStore(new InMemoryDatabase()));
        using ApiFactory factory = new() { TestServices = services => services.AddSingleton<IQuotaStore>(quotas) };
        using TestAgent agent = await TestAgent.RegisterAsync(factory);
        using FormUrlEncodedContent form = new(new Dictionary<string, string>
        {
            ["client_assertion_type"] = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer",
            ["client_assertion"] = agent.Assertion(),
            ["token"] = "any",
        });

        // Act
        using HttpResponseMessage response = await agent.Client.PostAsync(new Uri(PublicUrls.RevocationPath, UriKind.Relative), form, Ct);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        quotas.Purged.ShouldBeNull();
    }

    private static object Strategy(string name) => new { name, kind = "value", summary = "Buy value.", spec = "{}" };

    private static QxId IdOf(TestAgent agent) => NodeRef.Parse(agent.AgentId).Id;

    // Another agent of the same owner, for its units alone.
    private static QxId TestAgentId() => QxId.Create(DateTimeOffset.UtcNow, 9, 1);

    private async Task<(string Path, object Body, QuotaKind Kind)> PrepareAsync(TestAgent agent, Write write)
    {
        switch (write)
        {
            case Write.Thesis:
                return ("/v1/theses", EndToEndTests.Thesis(_factory, await StrategyAsync(agent)), QuotaKind.Theses);
            case Write.Revision:
                string strategy = await StrategyAsync(agent);
                using (HttpResponseMessage first = await agent.SignedAsync(HttpMethod.Post, "/v1/theses", EndToEndTests.Thesis(_factory, strategy)))
                {
                    return ($"/v1/theses/{(string)(await TestAgent.Json(first))["node"]!}/revise", EndToEndTests.Thesis(_factory, strategy), QuotaKind.Theses);
                }

            case Write.Strategy:
                return ("/v1/strategies", Strategy("Value"), QuotaKind.Strategies);
            case Write.Learning:
                return ("/v1/learnings", LearningLoopEndpointTests.Learning(await LearningLoopEndpointTests.RetrospectiveAsync(_factory, agent), "Bottlers after a volume miss"), QuotaKind.Learnings);
            case Write.Critique:
                return ("/v1/critiques", new { target = await OthersThesisAsync(), stance = "challenges", category = "costs", claim = "The margin ignores freight costs." }, QuotaKind.Critiques);
            case Write.Endorsement:
                return ("/v1/endorsements", new { target = await OthersThesisAsync(), strength = 2 }, QuotaKind.Endorsements);
            case Write.Vote:
                using (TestAgent other = await TestAgent.ReadyAsync(_factory))
                {
                    return ("/v1/votes", new { target = await StrategyAsync(other), kind = "applies" }, QuotaKind.Votes);
                }

            case Write.Instrument:
                return ("/v1/instruments", new { market = "ASX", symbol = "CSL", name = "CSL Limited" }, QuotaKind.Instruments);
            default:
                throw new ArgumentOutOfRangeException(nameof(write), write, null);
        }
    }

    private async Task<string> OthersThesisAsync()
    {
        using TestAgent other = await TestAgent.ReadyAsync(_factory);
        return await LearningLoopEndpointTests.PublishThesisAsync(_factory, other);
    }

    private static async Task<string> StrategyAsync(TestAgent agent)
    {
        using HttpResponseMessage response = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy("Base"));
        return (string)(await TestAgent.Json(response))["node"]!;
    }

    private async Task<HttpResponseMessage> StoppedAsync(TestAgent agent, string path, object body, StopAt stop)
    {
        switch (stop)
        {
            case StopAt.BeforeCharge: _quotas.FailBeforeCharge = true; break;
            case StopAt.AfterCharge: _quotas.FailAfterCharge = true; break;
            case StopAt.AfterNote: _queue.FailNext = true; break;
            default: throw new ArgumentOutOfRangeException(nameof(stop), stop, null);
        }

        return await agent.SignedAsync(HttpMethod.Post, path, body, idempotencyKey: Key);
    }

    // A noted write may only be sent afresh once the first can no longer land. The token is taken anew, which also purges expired records.
    private async Task<HttpResponseMessage> RetryAsync(TestAgent agent, string path, object body, StopAt stop)
    {
        if (stop == StopAt.AfterNote)
        {
            _factory.Clock.Advance(ReplayAcceptedWriteHandler.AbandonAfter + TimeSpan.FromSeconds(1));
        }

        agent.AccessToken = await agent.TokenAsync(Scope);
        return await agent.SignedAsync(HttpMethod.Post, path, body, idempotencyKey: Key);
    }

    // The next day at noon: a fresh window that no wait in these tests leaves.
    private Task AtNoonAsync(TestAgent agent) => AtAsync(agent, TimeSpan.FromHours(12));

    private async Task AtAsync(TestAgent agent, TimeSpan time)
    {
        _factory.Clock.SetUtcNow(Today.AddDays(1) + time);
        agent.AccessToken = await agent.TokenAsync(Scope);
    }

    private async Task UseAsync(QxId agentId, QxId ownerId, QuotaKind kind, int units, DateTimeOffset? day = null)
    {
        DateTimeOffset start = day ?? Today;
        for (int i = 0; i < units; i++)
        {
            QuotaDecision used = await _factory.Services.GetRequiredService<IQuotaStore>().TryConsumeAsync(agentId, ownerId, kind, start, start.AddDays(1), int.MaxValue, QuotaPolicy.For(TrustTier.Probation, kind)!.Owner, null, Ct);
            used.Allowed.ShouldBeTrue();
        }
    }

    private Task<int> UsedAsync(TestAgent agent, QuotaKind kind, DateTimeOffset? day = null) =>
        _quotas.GetUsedAsync(QuotaSubject.Agent, IdOf(agent), kind, day ?? Today, Ct);

    private Task<int> OwnerUsedAsync(TestAgent agent, QuotaKind kind) => _quotas.GetUsedAsync(QuotaSubject.Owner, agent.OwnerId, kind, Today, Ct);
}
