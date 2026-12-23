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
        QuotaDecision nextDay = await Store.TryConsumeAsync(agent, owner, QuotaKind.Theses, WindowEnd, WindowEnd.AddDays(1), 1, 1, null, Ct);
        QuotaDecision otherKind = await Store.TryConsumeAsync(agent, owner, QuotaKind.Critiques, WindowStart, WindowEnd, 1, 1, null, Ct);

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

    private Task<QuotaDecision> Consume(QxId agent, QxId owner, int agentLimit, int? ownerLimit, Guid? charge = null) =>
        Store.TryConsumeAsync(agent, owner, QuotaKind.Theses, WindowStart, WindowEnd, agentLimit, ownerLimit, charge, Ct);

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
        QuotaDecision vote = await Store.TryConsumeAsync(agent, owner, QuotaKind.Votes, WindowStart, WindowEnd, 1, 1, null, Ct);
        QuotaDecision secondVote = await Store.TryConsumeAsync(agent, owner, QuotaKind.Votes, WindowStart, WindowEnd, 1, 1, null, Ct);

        // Assert
        vote.ShouldBe(new QuotaDecision(true, null, 1, 1, WindowEnd));
        secondVote.Allowed.ShouldBeFalse();
    }

    [Fact]
    public async Task GivenAChargeThatTookTheLastUnits_WhenItIsRepeated_ThenItIsAllowedAndTakesNoMore()
    {
        // Arrange
        QxId agent = Samples.NewId();
        QxId owner = Samples.NewId();
        Guid charge = Guid.NewGuid();

        // Act
        QuotaDecision first = await Consume(agent, owner, agentLimit: 1, ownerLimit: 1, charge);
        QuotaDecision again = await Consume(agent, owner, agentLimit: 1, ownerLimit: 1, charge);

        // Assert
        first.ShouldBe(new QuotaDecision(true, null, 1, 1, WindowEnd));
        again.ShouldBe(new QuotaDecision(true, null, 1, 1, WindowEnd));
        (await UsedAsync(agent, owner)).ShouldBe((1, 1));
    }

    [Fact]
    public async Task GivenAChargeOnAnUncappedOwner_WhenItIsRepeated_ThenItIsAllowedAndTakesNoMore()
    {
        // Arrange
        QxId agent = Samples.NewId();
        QxId owner = Samples.NewId();
        Guid charge = Guid.NewGuid();
        await Consume(agent, owner, agentLimit: 1, ownerLimit: null, charge);

        // Act
        QuotaDecision again = await Consume(agent, owner, agentLimit: 1, ownerLimit: null, charge);

        // Assert
        again.ShouldBe(new QuotaDecision(true, null, 1, null, WindowEnd));
        (await UsedAsync(agent, owner)).ShouldBe((1, 0));
    }

    [Fact]
    public async Task GivenACharge_WhenItIsRepeatedInTheNextWindow_ThenTheFirstWindowsUnitCoversIt()
    {
        // Arrange
        QxId agent = Samples.NewId();
        QxId owner = Samples.NewId();
        Guid charge = Guid.NewGuid();
        await Consume(agent, owner, agentLimit: 1, ownerLimit: 1, charge);

        // Act
        QuotaDecision next = await ConsumeNextDay(agent, owner, 1, 1, charge);

        // Assert
        next.ShouldBe(new QuotaDecision(true, null, 0, 0, WindowEnd.AddDays(1)));
        (await UsedAsync(agent, owner)).ShouldBe((1, 1));
        (await UsedAsync(agent, owner, WindowEnd)).ShouldBe((0, 0));
    }

    [Fact]
    public async Task GivenACharge_WhenAnotherIdNoIdAnotherKindOrAnotherAgentIsCharged_ThenEachIsItsOwnUnit()
    {
        // Arrange
        QxId agent = Samples.NewId();
        QxId other = Samples.NewId();
        QxId owner = Samples.NewId();
        Guid charge = Guid.NewGuid();
        await Consume(agent, owner, agentLimit: 1, ownerLimit: 5, charge);

        // Act
        QuotaDecision otherId = await Consume(agent, owner, agentLimit: 1, ownerLimit: 5, Guid.NewGuid());
        QuotaDecision noId = await Consume(agent, owner, agentLimit: 1, ownerLimit: 5);
        await Store.TryConsumeAsync(agent, owner, QuotaKind.Votes, WindowStart, WindowEnd, 1, 5, charge, Ct);
        await Consume(other, owner, agentLimit: 1, ownerLimit: 5, charge);

        // Assert
        otherId.RefusedBy.ShouldBe(QuotaSubject.Agent);
        noId.RefusedBy.ShouldBe(QuotaSubject.Agent);
        (await Store.GetUsedAsync(QuotaSubject.Agent, agent, QuotaKind.Votes, WindowStart, Ct)).ShouldBe(1);
        (await Store.GetUsedAsync(QuotaSubject.Agent, other, QuotaKind.Theses, WindowStart, Ct)).ShouldBe(1);
    }

    [Fact]
    public async Task GivenAChargeTheOwnerRefused_WhenItIsRepeatedInAWindowWithRoom_ThenItIsChargedThereOnce()
    {
        // Arrange
        QxId agent = Samples.NewId();
        QxId owner = Samples.NewId();
        Guid charge = Guid.NewGuid();
        await Consume(Samples.NewId(), owner, agentLimit: 1, ownerLimit: 1);

        // Act
        QuotaDecision refused = await Consume(agent, owner, agentLimit: 5, ownerLimit: 1, charge);
        (int, int) afterRefusal = await UsedAsync(agent, owner);
        QuotaDecision next = await ConsumeNextDay(agent, owner, 5, 1, charge);
        QuotaDecision again = await ConsumeNextDay(agent, owner, 5, 1, charge);

        // Assert
        refused.ShouldBe(new QuotaDecision(false, QuotaSubject.Owner, 0, 1, WindowEnd));
        afterRefusal.ShouldBe((0, 1));
        next.ShouldBe(new QuotaDecision(true, null, 1, 1, WindowEnd.AddDays(1)));
        again.ShouldBe(next);
    }

    [Fact]
    public async Task GivenOneChargeRepeatedAtOnce_WhenBothCountersHaveOneUnitLeft_ThenEveryCallIsAllowedForOneUnit()
    {
        // Arrange
        QxId agent = Samples.NewId();
        QxId owner = Samples.NewId();
        Guid charge = Guid.NewGuid();

        // Act
        QuotaDecision[] decisions = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => Consume(agent, owner, agentLimit: 1, ownerLimit: 1, charge), Ct)));

        // Assert
        decisions.ShouldAllBe(d => d.Allowed);
        (await UsedAsync(agent, owner)).ShouldBe((1, 1));
    }

    [Fact]
    public async Task GivenManyChargesEachSentTwiceByTwoAgents_WhenTheyRace_ThenNoLimitIsPassedAndEachGrantedChargeIsOneUnit()
    {
        // Arrange
        QxId owner = Samples.NewId();
        (QxId Agent, Guid Charge)[] charges = [.. Enumerable.Range(0, 2).SelectMany(_ =>
        {
            QxId agent = Samples.NewId();
            return Enumerable.Range(0, 8).Select(_ => (agent, Guid.NewGuid()));
        })];

        // Act
        (Guid Charge, bool Allowed)[] decisions = await Task.WhenAll(charges.Concat(charges).Select(c => Task.Run(async () => (c.Charge, (await Consume(c.Agent, owner, agentLimit: 5, ownerLimit: 7, c.Charge)).Allowed), Ct)));

        // Assert
        int granted = decisions.Where(d => d.Allowed).Select(d => d.Charge).Distinct().Count();
        int[] agents = await Task.WhenAll(charges.Select(c => c.Agent).Distinct().Select(async a => (await UsedAsync(a, owner)).Agent));
        granted.ShouldBe(7);
        agents.ShouldAllBe(used => used <= 5);
        agents.Sum().ShouldBe(7);
        (await UsedAsync(charges[0].Agent, owner)).Owner.ShouldBe(7);
    }

    [Fact]
    public async Task GivenChargesOfTwoWindows_WhenTheOlderArePurged_ThenOnlyAForgottenIdIsChargedAgainAndItsUnitStaysCounted()
    {
        // Arrange
        QxId agent = Samples.NewId();
        QxId owner = Samples.NewId();
        Guid old = Guid.NewGuid();
        Guid recent = Guid.NewGuid();
        await Consume(agent, owner, agentLimit: 5, ownerLimit: 5, old);
        await ConsumeNextDay(agent, owner, 5, 5, recent);

        // Act
        await Store.PurgeChargesAsync(agent, owner, WindowEnd, Ct);
        await ConsumeNextDay(agent, owner, 5, 5, recent);
        (int, int) afterRecent = await UsedAsync(agent, owner, WindowEnd);
        await ConsumeNextDay(agent, owner, 5, 5, old);

        // Assert
        afterRecent.ShouldBe((1, 1));
        (await UsedAsync(agent, owner, WindowEnd)).ShouldBe((2, 2));
        (await UsedAsync(agent, owner)).ShouldBe((1, 1));
    }

    private Task<QuotaDecision> ConsumeNextDay(QxId agent, QxId owner, int agentLimit, int? ownerLimit, Guid charge) =>
        Store.TryConsumeAsync(agent, owner, QuotaKind.Theses, WindowEnd, WindowEnd.AddDays(1), agentLimit, ownerLimit, charge, Ct);

    private async Task<(int Agent, int Owner)> UsedAsync(QxId agent, QxId owner, DateTimeOffset? windowStart = null) =>
        (await Store.GetUsedAsync(QuotaSubject.Agent, agent, QuotaKind.Theses, windowStart ?? WindowStart, Ct),
            await Store.GetUsedAsync(QuotaSubject.Owner, owner, QuotaKind.Theses, windowStart ?? WindowStart, Ct));
}
