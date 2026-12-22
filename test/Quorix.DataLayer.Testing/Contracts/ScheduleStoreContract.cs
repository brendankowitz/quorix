// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>The <see cref="IDueClaimStore"/> and <see cref="IEnforcementStore"/> contracts.</summary>
public abstract class ScheduleStoreContract(IStorageFactory factory) : StorageContract(factory)
{
    [Fact]
    public async Task GivenDueClaims_WhenAddedTwiceListedAndRemoved_ThenTheScheduleHoldsEachClaimOncePerMarketDay()
    {
        // Arrange
        string market = Samples.NewMarket();
        DateOnly day = new(2026, 9, 18);
        List<DueClaim> due = [.. Enumerable.Range(0, 4).Select(i => new DueClaim(market, day, Samples.NewId(), new VersionRef(Samples.NewId(), 1), i % 2 == 0 ? Samples.Now.AddTicks(i) : null, BindsIssuer: i == 2))];
        foreach (DueClaim claim in due)
        {
            await Storage.Due.AddAsync(claim, Ct);
        }

        await Storage.Due.AddAsync(due[0], Ct);
        await Storage.Due.AddAsync(new DueClaim(market, day.AddDays(1), Samples.NewId(), new VersionRef(Samples.NewId(), 1)), Ct);
        await Storage.Due.AddAsync(new DueClaim(Samples.NewMarket(), day, Samples.NewId(), new VersionRef(Samples.NewId(), 1)), Ct);

        // Act
        List<DueClaim> listed = await Equivalence.ReadAllAsync(t => Storage.Due.ListAsync(market, day, DateTimeOffset.MaxValue, 3, t, Ct));
        await Storage.Due.RemoveAsync(due[1], Ct);
        await Storage.Due.RemoveAsync(due[1], Ct);
        await Storage.Due.RemoveAsync(new DueClaim(market, day, Samples.NewId(), new VersionRef(Samples.NewId(), 1)), Ct);
        List<DueClaim> remaining = await Equivalence.ReadAllAsync(t => Storage.Due.ListAsync(market, day, DateTimeOffset.MaxValue, 10, t, Ct));

        // Assert
        listed.ShouldBe(due.OrderBy(d => d.Key, StringComparer.Ordinal));
        remaining.ShouldBe(due.Where(d => d != due[1]).OrderBy(d => d.Key, StringComparer.Ordinal));
    }

    [Fact]
    public async Task GivenADayNotOverYet_WhenListedByATime_ThenOnlyRowsWhoseDeadlinePassedAreListedAcrossPages()
    {
        // Arrange: on 18 September at 15:00, rows due at 10:00, 15:00 and 21:00, and one with no deadline stored; the
        // day before is over, so all its rows are listed, a deadline or not.
        string market = Samples.NewMarket();
        DateOnly day = new(2026, 9, 18);
        DateTimeOffset now = new(2026, 9, 18, 15, 0, 0, TimeSpan.Zero);
        DueClaim Row(DateOnly on, DateTimeOffset? by) => new(market, on, Samples.NewId(), new VersionRef(Samples.NewId(), 1), by);
        DueClaim morning = Row(day, now.AddHours(-5));
        DueClaim exactly = Row(day, now);
        DueClaim evening = Row(day, now.AddHours(6));
        DueClaim unknown = Row(day, null);
        DueClaim yesterday = Row(day.AddDays(-1), null);
        DueClaim moved = Row(day.AddDays(-1), now.AddDays(-3));
        foreach (DueClaim row in new[] { morning, exactly, evening, unknown, yesterday, moved })
        {
            await Storage.Due.AddAsync(row, Ct);
        }

        // Act
        List<DueClaim> today = await Equivalence.ReadAllAsync(t => Storage.Due.ListAsync(market, day, now, 1, t, Ct));
        List<DueClaim> before = await Equivalence.ReadAllAsync(t => Storage.Due.ListAsync(market, day.AddDays(-1), now, 1, t, Ct));
        List<DueClaim> atMidnight = await Equivalence.ReadAllAsync(t => Storage.Due.ListAsync(market, day, new DateTimeOffset(2026, 9, 19, 0, 0, 0, TimeSpan.Zero), 10, t, Ct));

        // Assert
        today.ShouldBe(new[] { morning, exactly }.OrderBy(d => d.Key, StringComparer.Ordinal));
        before.ShouldBe(new[] { yesterday, moved }.OrderBy(d => d.Key, StringComparer.Ordinal));
        atMidnight.ShouldBe(new[] { morning, exactly, evening, unknown }.OrderBy(d => d.Key, StringComparer.Ordinal));
    }

    [Fact]
    public async Task GivenAClaimsSettlementAndBindingRowsOnOneDay_WhenEitherIsReplacedOrRemoved_ThenTheOtherStays()
    {
        // Arrange
        string market = Samples.NewMarket();
        DateOnly day = new(2026, 9, 18);
        DueClaim settles = new(market, day, Samples.NewId(), new VersionRef(Samples.NewId(), 1), Samples.Now.AddDays(1));
        DueClaim binds = settles with { By = Samples.Now, BindsIssuer = true };
        await Storage.Due.AddAsync(settles, Ct);

        // Act
        await Storage.Due.AddAsync(binds, Ct);
        List<DueClaim> both = await Equivalence.ReadAllAsync(t => Storage.Due.ListAsync(market, day, DateTimeOffset.MaxValue, 10, t, Ct));
        await Storage.Due.RemoveAsync(binds, Ct);
        List<DueClaim> afterBinding = await Equivalence.ReadAllAsync(t => Storage.Due.ListAsync(market, day, DateTimeOffset.MaxValue, 10, t, Ct));
        await Storage.Due.AddAsync(binds, Ct);
        await Storage.Due.RemoveAsync(settles, Ct);
        List<DueClaim> afterSettling = await Equivalence.ReadAllAsync(t => Storage.Due.ListAsync(market, day, DateTimeOffset.MaxValue, 10, t, Ct));

        // Assert
        both.ShouldBe([settles, binds]);
        afterBinding.ShouldBe([settles]);
        afterSettling.ShouldBe([binds]);
    }

    [Fact]
    public async Task GivenEnforcementActions_WhenAppendedReplayedAndChanged_ThenTheyListNewestFirstAndChangesAreRefused()
    {
        // Arrange
        NodeRef subject = new(NodeType.Agent, Samples.NewId());
        EnforcementAction first = Samples.Enforcement(subject);
        EnforcementAction second = Samples.Enforcement(subject) with { Step = SanctionStep.AgentBan, DecidedBy = DecisionMaker.Human, ReviewerIds = [Samples.NewId()], EndsAt = null, Supersedes = first.Id };
        EnforcementAction third = Samples.Enforcement(subject) with { Appeal = AppealState.Requested };

        // Act
        WriteOutcome created = await Storage.Enforcement.AppendAsync(first, Ct);
        WriteOutcome replay = await Storage.Enforcement.AppendAsync(first with { Evidence = [.. first.Evidence] }, Ct);
        WriteOutcome changed = await Storage.Enforcement.AppendAsync(first with { ReasonCode = "spam" }, Ct);
        await Storage.Enforcement.AppendAsync(second, Ct);
        await Storage.Enforcement.AppendAsync(third, Ct);
        await Storage.Enforcement.AppendAsync(Samples.Enforcement(new NodeRef(NodeType.Agent, Samples.NewId())), Ct);
        List<EnforcementAction> listed = await Equivalence.ReadAllAsync(t => Storage.Enforcement.ListAsync(subject, 2, t, Ct));

        // Assert
        created.ShouldBe(WriteOutcome.Created);
        replay.ShouldBe(WriteOutcome.AlreadyExists);
        changed.ShouldBe(WriteOutcome.Conflict);
        listed.Select(a => a.Id).ShouldBe([third.Id, second.Id, first.Id]);
        listed[1].ShouldBeEquivalentJson(second);
        listed[2].ShouldBeEquivalentJson(first);
    }

    [Fact]
    public async Task GivenSuccessorsRacingForOneAction_WhenAppended_ThenExactlyOneWinsAndEveryCallerIsToldWhich()
    {
        for (int round = 0; round < 5; round++)
        {
            // Arrange
            NodeRef subject = new(NodeType.Agent, Samples.NewId());
            EnforcementAction appealed = Samples.Enforcement(subject) with { Appeal = AppealState.Requested };
            await Storage.Enforcement.AppendAsync(appealed, Ct);
            List<EnforcementAction> rivals = [.. Enumerable.Range(0, 6).Select(i => appealed with
            {
                Id = Samples.NewId(),
                Supersedes = appealed.Id,
                Appeal = i % 2 == 0 ? AppealState.Overturned : AppealState.Upheld,
                DecidedBy = DecisionMaker.Human,
                ReviewerIds = [Samples.NewId()],
            })];

            // Act
            SuccessorAppend[] appends = await Task.WhenAll(rivals.Select(r => Task.Run(() => Storage.Enforcement.AppendSuccessorAsync(r, Ct), Ct)));
            EnforcementAction[] winners = [.. appends.Select(a => a.Winner)];
            EnforcementAction retry = (await Storage.Enforcement.AppendSuccessorAsync(rivals[0] with { Id = Samples.NewId() }, Ct)).Winner;
            List<EnforcementAction> listed = await Equivalence.ReadAllAsync(t => Storage.Enforcement.ListAsync(subject, 10, t, Ct));

            // Assert
            winners.Select(w => w.Id).Distinct().ShouldHaveSingleItem();
            EnforcementAction winner = rivals.Single(r => r.Id == winners[0].Id);
            winners.ShouldAllBe(w => w.Appeal == winner.Appeal && w.ReviewerIds.SequenceEqual(winner.ReviewerIds));
            retry.Id.ShouldBe(winner.Id);
            appends.ShouldAllBe(a => a.Outcome != WriteOutcome.Conflict);
            listed.Where(a => a.Supersedes == appealed.Id).Select(a => a.Id).ShouldBe([winner.Id]);
            listed.Single(a => a.Id == winner.Id).ShouldBeEquivalentJson(winner);
        }
    }

    [Fact]
    public async Task GivenADifferentActionStoredUnderTheSuccessorsId_WhenAppendedAsASuccessor_ThenTheCollisionIsReported()
    {
        // Arrange: an unrelated action already holds the ID the successor will use.
        NodeRef subject = new(NodeType.Agent, Samples.NewId());
        EnforcementAction appealed = Samples.Enforcement(subject) with { Appeal = AppealState.Requested };
        await Storage.Enforcement.AppendAsync(appealed, Ct);
        EnforcementAction squatter = Samples.Enforcement(subject) with { ReasonCode = "spam" };
        await Storage.Enforcement.AppendAsync(squatter, Ct);
        EnforcementAction successor = appealed with { Id = squatter.Id, Supersedes = appealed.Id, Appeal = AppealState.Upheld, DecidedBy = DecisionMaker.Human, ReviewerIds = [Samples.NewId()] };

        // Act
        SuccessorAppend first = await Storage.Enforcement.AppendSuccessorAsync(successor, Ct);
        SuccessorAppend again = await Storage.Enforcement.AppendSuccessorAsync(successor with { Id = Samples.NewId() }, Ct);

        // Assert
        first.Outcome.ShouldBe(WriteOutcome.Conflict);
        again.Winner.Id.ShouldBe(squatter.Id);
        again.Outcome.ShouldBe(WriteOutcome.Conflict);
        List<EnforcementAction> listed = await Equivalence.ReadAllAsync(t => Storage.Enforcement.ListAsync(subject, 10, t, Ct));
        listed.Single(a => a.Id == squatter.Id).ReasonCode.ShouldBe("spam");
        listed.ShouldNotContain(a => a.Supersedes == appealed.Id);
    }

    [Fact]
    public async Task GivenAnActionWithoutASupersededLink_WhenAppendedAsASuccessor_ThenItIsRejected()
    {
        EnforcementAction action = Samples.Enforcement(new NodeRef(NodeType.Agent, Samples.NewId()));
        await Should.ThrowAsync<ArgumentException>(() => Storage.Enforcement.AppendSuccessorAsync(action, Ct));
    }

    [Theory]
    [InlineData("nyse")]
    [InlineData("NY SE")]
    [InlineData("NYSE:KO")]
    [InlineData("")]
    public async Task GivenAMalformedMarketCode_WhenSchedulingOrListing_ThenItIsRejected(string market)
    {
        DateOnly day = new(2026, 9, 18);
        await Should.ThrowAsync<ArgumentException>(() => Storage.Due.AddAsync(new DueClaim(market, day, Samples.NewId(), new VersionRef(Samples.NewId(), 1)), Ct));
        await Should.ThrowAsync<ArgumentException>(() => Storage.Due.ListAsync(market, day, DateTimeOffset.MaxValue, 10, null, Ct));
    }

    [Fact]
    public async Task GivenEnforcementWithRulesVersionAndPriorTiers_WhenAppendedAndListed_ThenEveryFieldRoundTrips()
    {
        // Arrange
        NodeRef subject = new(NodeType.Owner, Samples.NewId());
        EnforcementAction action = Samples.Enforcement(subject) with
        {
            Step = SanctionStep.OwnerBan,
            RulesVersion = "2026-06",
            PriorTier = TrustTier.Active,
            PriorAgentTiers = [new AgentPriorTier(Samples.NewId(), TrustTier.Trusted), new AgentPriorTier(Samples.NewId(), TrustTier.Probation)],
        };
        EnforcementAction bare = Samples.Enforcement(subject);

        // Act
        WriteOutcome created = await Storage.Enforcement.AppendAsync(action, Ct);
        WriteOutcome replay = await Storage.Enforcement.AppendAsync(action with { PriorAgentTiers = [.. action.PriorAgentTiers] }, Ct);
        WriteOutcome changed = await Storage.Enforcement.AppendAsync(action with { PriorAgentTiers = [action.PriorAgentTiers[0]] }, Ct);
        await Storage.Enforcement.AppendAsync(bare, Ct);
        List<EnforcementAction> listed = await Equivalence.ReadAllAsync(t => Storage.Enforcement.ListAsync(subject, 10, t, Ct));

        // Assert
        created.ShouldBe(WriteOutcome.Created);
        replay.ShouldBe(WriteOutcome.AlreadyExists);
        changed.ShouldBe(WriteOutcome.Conflict);
        listed.Count.ShouldBe(2);
        listed[1].ShouldBeEquivalentJson(action);
        listed[1].PriorAgentTiers.ShouldBe(action.PriorAgentTiers);
        listed[0].ShouldBeEquivalentJson(bare);
        listed[0].PriorTier.ShouldBeNull();
        listed[0].PriorAgentTiers.ShouldBeEmpty();
    }
}
