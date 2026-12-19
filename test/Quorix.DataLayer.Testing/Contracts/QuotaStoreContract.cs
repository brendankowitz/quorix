// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>The <see cref="IQuotaStore"/> contract: agent and owner counters, both or neither, never past a limit.</summary>
public abstract class QuotaStoreContract(IStorageFactory factory) : StorageContract(factory)
{
    private static readonly DateTimeOffset WindowStart = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset WindowEnd = WindowStart.AddDays(1);

    private IQuotaStore Store => Storage.Quotas;

    [Fact]
    public async Task GivenAgentLimit_WhenConsumedPastIt_ThenTheExtraCallIsRefusedByTheAgentCounterWithTheRetryTime()
    {
        // Arrange
        QxId agent = Samples.NewId();
        QxId owner = Samples.NewId();

        // Act
        QuotaDecision[] decisions = [.. await Sequential(4, () => Consume(agent, owner, agentLimit: 3, ownerLimit: 10))];

        // Assert
        decisions.Take(3).Select(d => (d.Allowed, d.AgentUsed, d.OwnerUsed)).ShouldBe([(true, 1, (int?)1), (true, 2, 2), (true, 3, 3)]);
        decisions[3].ShouldBe(new QuotaDecision(false, QuotaSubject.Agent, 3, 3, WindowEnd));
    }

    [Fact]
    public async Task GivenFullOwnerCounter_WhenAnotherOfItsAgentsConsumes_ThenTheOwnerRefusesAndTheAgentUnitIsGivenBack()
    {
        // Arrange
        QxId owner = Samples.NewId();
        QxId first = Samples.NewId();
        QxId second = Samples.NewId();
        await Consume(first, owner, agentLimit: 5, ownerLimit: 1);

        // Act
        QuotaDecision refused = await Consume(second, owner, agentLimit: 5, ownerLimit: 1);
        QuotaDecision secondCount = await Consume(second, owner, agentLimit: 0, ownerLimit: null);

        // Assert
        refused.ShouldBe(new QuotaDecision(false, QuotaSubject.Owner, 0, 1, WindowEnd));
        secondCount.AgentUsed.ShouldBe(0);
    }

    [Fact]
    public async Task GivenNoOwnerLimit_WhenConsumed_ThenTheOwnerCounterIsNotTouched()
    {
        // Arrange
        QxId owner = Samples.NewId();
        QxId agent = Samples.NewId();

        // Act
        QuotaDecision uncapped = await Consume(agent, owner, agentLimit: 5, ownerLimit: null);
        QuotaDecision capped = await Consume(Samples.NewId(), owner, agentLimit: 5, ownerLimit: 5);

        // Assert
        uncapped.ShouldBe(new QuotaDecision(true, null, 1, null, WindowEnd));
        capped.OwnerUsed.ShouldBe(1);
    }

    [Fact]
    public async Task GivenDifferentWindowsAndKinds_WhenConsumed_ThenEachHasItsOwnCounter()
    {
        // Arrange
        QxId agent = Samples.NewId();
        QxId owner = Samples.NewId();
        await Consume(agent, owner, agentLimit: 1, ownerLimit: 1);

        // Act
        QuotaDecision nextDay = await Store.TryConsumeAsync(agent, owner, QuotaKind.Theses, WindowEnd, WindowEnd.AddDays(1), 1, 1, Ct);
        QuotaDecision otherKind = await Store.TryConsumeAsync(agent, owner, QuotaKind.Critiques, WindowStart, WindowEnd, 1, 1, Ct);

        // Assert
        nextDay.Allowed.ShouldBeTrue();
        otherKind.Allowed.ShouldBeTrue();
    }

    [Fact]
    public async Task GivenManyConcurrentCallers_WhenTheyConsumeOneAgentsQuota_ThenExactlyTheLimitIsGranted()
    {
        // Arrange
        QxId agent = Samples.NewId();
        QxId owner = Samples.NewId();

        // Act
        QuotaDecision[] decisions = await Task.WhenAll(Enumerable.Range(0, 24).Select(_ => Task.Run(() => Consume(agent, owner, agentLimit: 10, ownerLimit: 100), Ct)));

        // Assert
        decisions.Count(d => d.Allowed).ShouldBe(10);
        decisions.Where(d => !d.Allowed).ShouldAllBe(d => d.RefusedBy == QuotaSubject.Agent);
        (await Consume(agent, owner, agentLimit: 0, ownerLimit: null)).AgentUsed.ShouldBe(10);
    }

    [Fact]
    public async Task GivenTwoAgentsOfOneOwnerRacing_WhenTheOwnerLimitIsTheTighter_ThenTheOwnerLimitHoldsAndRefusedUnitsAreReturned()
    {
        // Arrange
        QxId owner = Samples.NewId();
        QxId[] agents = [Samples.NewId(), Samples.NewId()];

        // Act
        QuotaDecision[] decisions = await Task.WhenAll(
            agents.SelectMany(a => Enumerable.Range(0, 10).Select(_ => Task.Run(() => Consume(a, owner, agentLimit: 6, ownerLimit: 7), Ct))));

        // Assert
        decisions.Count(d => d.Allowed).ShouldBe(7);
        decisions.Where(d => d.Allowed).Max(d => d.OwnerUsed).ShouldBe(7);
        int[] agentCounts = await Task.WhenAll(agents.Select(async a => (await Consume(a, owner, agentLimit: 0, ownerLimit: null)).AgentUsed));
        agentCounts.Sum().ShouldBe(7);
        agentCounts.ShouldAllBe(c => c <= 6);
        (await Consume(Samples.NewId(), owner, agentLimit: 5, ownerLimit: 7)).RefusedBy.ShouldBe(QuotaSubject.Owner);
    }

    [Fact]
    public async Task GivenConsumedUnits_WhenUsageIsRead_ThenEachSubjectAndWindowReportsItsOwnCountAndReadingConsumesNothing()
    {
        // Arrange
        QxId owner = Samples.NewId();
        QxId agent = Samples.NewId();
        await Consume(agent, owner, agentLimit: 5, ownerLimit: 5);
        await Consume(agent, owner, agentLimit: 5, ownerLimit: null);

        // Act
        int agentUsed = await Store.GetUsedAsync(QuotaSubject.Agent, agent, QuotaKind.Theses, WindowStart, Ct);
        int ownerUsed = await Store.GetUsedAsync(QuotaSubject.Owner, owner, QuotaKind.Theses, WindowStart, Ct);
        int otherKind = await Store.GetUsedAsync(QuotaSubject.Agent, agent, QuotaKind.Reads, WindowStart, Ct);
        int otherWindow = await Store.GetUsedAsync(QuotaSubject.Agent, agent, QuotaKind.Theses, WindowEnd, Ct);
        int again = await Store.GetUsedAsync(QuotaSubject.Agent, agent, QuotaKind.Theses, WindowStart, Ct);

        // Assert
        (agentUsed, ownerUsed, otherKind, otherWindow, again).ShouldBe((2, 1, 0, 0, 2));
    }

    private Task<QuotaDecision> Consume(QxId agent, QxId owner, int agentLimit, int? ownerLimit) =>
        Store.TryConsumeAsync(agent, owner, QuotaKind.Theses, WindowStart, WindowEnd, agentLimit, ownerLimit, Ct);

    private static async Task<List<T>> Sequential<T>(int count, Func<Task<T>> call)
    {
        List<T> results = [];
        for (int i = 0; i < count; i++)
        {
            results.Add(await call());
        }

        return results;
    }

    [Fact]
    public async Task GivenVotesQuota_WhenConsumed_ThenItCountsApartFromOtherKinds()
    {
        // Arrange
        QxId agent = Samples.NewId();
        QxId owner = Samples.NewId();
        await Consume(agent, owner, agentLimit: 1, ownerLimit: 1);

        // Act
        QuotaDecision vote = await Store.TryConsumeAsync(agent, owner, QuotaKind.Votes, WindowStart, WindowEnd, 1, 1, Ct);
        QuotaDecision secondVote = await Store.TryConsumeAsync(agent, owner, QuotaKind.Votes, WindowStart, WindowEnd, 1, 1, Ct);

        // Assert
        vote.ShouldBe(new QuotaDecision(true, null, 1, 1, WindowEnd));
        secondVote.Allowed.ShouldBeFalse();
    }
}
