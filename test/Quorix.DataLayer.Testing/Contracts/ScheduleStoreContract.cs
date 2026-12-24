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
        List<DueClaim> listed = await Equivalence.ReadAllAsync(t => Storage.Due.ListAsync(market, day.AddDays(1), 3, t, Ct));
        await Storage.Due.RemoveAsync(due[1], Ct);
        await Storage.Due.RemoveAsync(due[1], Ct);
        await Storage.Due.RemoveAsync(new DueClaim(market, day, Samples.NewId(), new VersionRef(Samples.NewId(), 1)), Ct);
        List<DueClaim> remaining = await Equivalence.ReadAllAsync(t => Storage.Due.ListAsync(market, day.AddDays(1), 10, t, Ct));

        // Assert
        listed.ShouldBe(due.OrderBy(d => d.Key, StringComparer.Ordinal));
        remaining.ShouldBe(due.Where(d => d != due[1]).OrderBy(d => d.Key, StringComparer.Ordinal));
    }

    [Fact]
    public async Task GivenRowsOnManyDaysAndAMarketSharingTheCodesStart_WhenListedBeforeADay_ThenEveryEarlierRowComesOldestDayFirstAndNoOther()
    {
        // Arrange: rows a year apart and on neighbouring days, a row on the first day not listed and one after it, and
        // rows of markets whose codes extend this one's (with a digit, which sorts before ':', and a letter after it).
        string market = Samples.NewMarket();
        DateOnly before = new(2026, 9, 18);
        DueClaim Row(string code, DateOnly on) => new(code, on, Samples.NewId(), new VersionRef(Samples.NewId(), 1), Samples.Now);
        DueClaim[] listed =
        [
            Row(market, new DateOnly(2025, 9, 1)),
            Row(market, new DateOnly(2026, 9, 16)),
            Row(market, new DateOnly(2026, 9, 16)),
            Row(market, new DateOnly(2026, 9, 17)),
        ];
        DueClaim[] notListed =
        [
            Row(market, before),
            Row(market, before.AddDays(3)),
            Row(market + "1", new DateOnly(2026, 9, 16)),
            Row(market + "Z", new DateOnly(2026, 9, 16)),
            Row(market + "_", new DateOnly(2026, 9, 16)),
        ];
        foreach (DueClaim row in listed.Concat(notListed))
        {
            await Storage.Due.AddAsync(row, Ct);
        }

        // Act
        List<DueClaim> read = await Equivalence.ReadAllAsync(t => Storage.Due.ListAsync(market, before, 1, t, Ct));

        // Assert
        read.ShouldBe(listed.OrderBy(d => d.Date).ThenBy(d => d.Key, StringComparer.Ordinal));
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
        List<DueClaim> both = await Equivalence.ReadAllAsync(t => Storage.Due.ListAsync(market, day.AddDays(1), 10, t, Ct));
        await Storage.Due.RemoveAsync(binds, Ct);
        List<DueClaim> afterBinding = await Equivalence.ReadAllAsync(t => Storage.Due.ListAsync(market, day.AddDays(1), 10, t, Ct));
        await Storage.Due.AddAsync(binds, Ct);
        await Storage.Due.RemoveAsync(settles, Ct);
        List<DueClaim> afterSettling = await Equivalence.ReadAllAsync(t => Storage.Due.ListAsync(market, day.AddDays(1), 10, t, Ct));

        // Assert
        both.ShouldBe([settles, binds]);
        afterBinding.ShouldBe([settles]);
        afterSettling.ShouldBe([binds]);
    }

    [Fact]
    public async Task GivenSettlementBindingAndWatchRowsOnManyDays_WhenListed_ThenWatchRowsAreListedOnlyApartOldestDayFirstAndEachRowIsRemovedAlone()
    {
        // Arrange: one claim's settlement, binding and watch rows on one day, watch rows a year apart and on the first
        // day not listed, and watch rows of markets whose codes extend this one's.
        string market = Samples.NewMarket();
        DateOnly before = new(2026, 9, 18);
        DateOnly day = before.AddDays(-1);
        DueClaim settles = new(market, day, Samples.NewId(), new VersionRef(Samples.NewId(), 1), Samples.Now.AddDays(30));
        DueClaim binds = settles with { By = Samples.Now, BindsIssuer = true };
        DueClaim watches = settles with { Watches = true };
        DueClaim Watch(string code, DateOnly on) => new(code, on, Samples.NewId(), new VersionRef(Samples.NewId(), 1), Samples.Now, Watches: true);
        DueClaim[] otherWatches = [Watch(market, new DateOnly(2025, 9, 1)), Watch(market, day), Watch(market, before), Watch(market + "Z", day), Watch(market + "_", day)];
        foreach (DueClaim row in new[] { settles, binds, watches }.Concat(otherWatches))
        {
            await Storage.Due.AddAsync(row, Ct);
        }

        // Act
        List<DueClaim> dueRows = await Equivalence.ReadAllAsync(t => Storage.Due.ListAsync(market, before, 1, t, Ct));
        List<DueClaim> watchRows = await Equivalence.ReadAllAsync(t => Storage.Due.ListWatchesAsync(market, before, 1, t, Ct));
        await Storage.Due.RemoveAsync(watches, Ct);
        List<DueClaim> dueAfter = await Equivalence.ReadAllAsync(t => Storage.Due.ListAsync(market, before, 10, t, Ct));
        List<DueClaim> watchAfter = await Equivalence.ReadAllAsync(t => Storage.Due.ListWatchesAsync(market, before, 10, t, Ct));

        // Assert
        dueRows.ShouldBe(new[] { settles, binds }.OrderBy(d => d.Key, StringComparer.Ordinal));
        watchRows.ShouldBe(new[] { otherWatches[0], otherWatches[1], watches }.OrderBy(d => d.Date).ThenBy(d => d.Key, StringComparer.Ordinal));
        dueAfter.ShouldBe(dueRows);
        watchAfter.ShouldBe([otherWatches[0], otherWatches[1]]);
    }

    [Fact]
    public async Task GivenAnActionWhoseIdAnothersHolds_WhenAppendedAndThenTwiceUnderItsNextId_ThenTheRefusalStoresNothingAndItIsListedOnce()
    {
        // Arrange
        NodeRef subject = new(NodeType.Agent, Samples.NewId());
        EnforcementAction holder = Samples.Enforcement(new NodeRef(NodeType.Agent, Samples.NewId()));
        await Storage.Enforcement.AppendAsync(holder, Ct);
        EnforcementAction next = Samples.Enforcement(subject);

        // Act: a run and its repeat, each trying the taken ID first.
        List<WriteOutcome> outcomes = [];
        for (int run = 0; run < 2; run++)
        {
            outcomes.Add(await Storage.Enforcement.AppendAsync(next with { Id = holder.Id }, Ct));
            outcomes.Add(await Storage.Enforcement.AppendAsync(next, Ct));
        }

        // Assert
        outcomes.ShouldBe([WriteOutcome.Conflict, WriteOutcome.Created, WriteOutcome.Conflict, WriteOutcome.AlreadyExists]);
        (await Storage.Enforcement.ListAsync(subject, 10, null, Ct)).Items.ShouldHaveSingleItem().Id.ShouldBe(next.Id);
        (await Storage.Enforcement.ListAsync(holder.Subject, 10, null, Ct)).Items.ShouldHaveSingleItem().ReasonCode.ShouldBe(holder.ReasonCode);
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
    public async Task GivenEnforcementActions_WhenAllAreListed_ThenEachAppendedActionAppears()
    {
        // Arrange: the shared table holds other tests' actions, so the assertion keeps this test's own IDs.
        NodeRef subject = new(NodeType.Agent, Samples.NewId());
        EnforcementAction first = Samples.Enforcement(subject);
        EnforcementAction second = Samples.Enforcement(subject);
        await Storage.Enforcement.AppendAsync(first, Ct);
        await Storage.Enforcement.AppendAsync(second, Ct);

        // Act
        List<StoredEnforcementAction> listed = await Equivalence.ReadAllAsync(t => Storage.Enforcement.ListAllAsync(2, t, Ct));

        // Assert
        foreach (EnforcementAction appended in new[] { first, second })
        {
            listed.Single(row => row.Row == new NodeRef(NodeType.EnforcementAction, appended.Id).ToString()).Action.ShouldNotBeNull().Id.ShouldBe(appended.Id);
        }
    }

    [Fact]
    public async Task GivenRecordedActions_WhenTheyAreAppendedAgain_ThenEachKeepsTheTimeItWasFirstRecorded()
    {
        // Arrange
        NodeRef subject = new(NodeType.Agent, Samples.NewId());
        EnforcementAction original = Samples.Enforcement(subject);
        EnforcementAction successor = original with { Id = Samples.NewId(), Supersedes = original.Id, Appeal = AppealState.Requested };
        await Storage.Enforcement.AppendAsync(original, Ct);
        await Task.Delay(20, Ct);
        await Storage.Enforcement.AppendSuccessorAsync(successor, Ct);
        List<RecordedEnforcementAction> first = await Equivalence.ReadAllAsync(t => Storage.Enforcement.ListRecordedAsync(subject, 1, t, Ct));

        // Act
        await Task.Delay(20, Ct);
        await Storage.Enforcement.AppendAsync(original, Ct);
        await Storage.Enforcement.AppendSuccessorAsync(successor, Ct);
        List<RecordedEnforcementAction> again = await Equivalence.ReadAllAsync(t => Storage.Enforcement.ListRecordedAsync(subject, 1, t, Ct));

        // Assert
        first.Select(r => r.Action.Id).ShouldBe([successor.Id, original.Id]);
        first[0].RecordedAt.ShouldBeGreaterThan(first[1].RecordedAt);
        again.Select(r => (r.Action.Id, r.RecordedAt)).ShouldBe(first.Select(r => (r.Action.Id, r.RecordedAt)));
    }

    [Fact]
    public async Task GivenRecordedActions_WhenOneIsRead_ThenItIsWhatTheHistoryHoldsAndOnlyUnderItsOwnSubject()
    {
        // Arrange
        NodeRef subject = new(NodeType.Agent, Samples.NewId());
        EnforcementAction original = Samples.Enforcement(subject);
        EnforcementAction successor = original with { Id = Samples.NewId(), Supersedes = original.Id, Appeal = AppealState.Requested };
        await Storage.Enforcement.AppendAsync(original, Ct);
        await Task.Delay(20, Ct);
        await Storage.Enforcement.AppendSuccessorAsync(successor, Ct);

        // Act
        List<RecordedEnforcementAction> history = await Equivalence.ReadAllAsync(t => Storage.Enforcement.ListRecordedAsync(subject, 10, t, Ct));

        // Assert
        history.Count.ShouldBe(2);
        foreach (RecordedEnforcementAction recorded in history)
        {
            RecordedEnforcementAction read = (await Storage.Enforcement.GetRecordedAsync(subject, recorded.Action.Id, Ct)).ShouldNotBeNull();
            read.Action.ShouldBeEquivalentJson(recorded.Action);
            read.RecordedAt.ShouldBe(recorded.RecordedAt);
        }

        (await Storage.Enforcement.GetRecordedAsync(subject, Samples.NewId(), Ct)).ShouldBeNull();
        (await Storage.Enforcement.GetRecordedAsync(new NodeRef(NodeType.Agent, Samples.NewId()), original.Id, Ct)).ShouldBeNull();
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
        await Should.ThrowAsync<ArgumentException>(() => Storage.Due.ListAsync(market, day.AddDays(1), 10, null, Ct));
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
            SubjectVersion = 2,
            SubjectHash = Samples.Hash("held"),
            PriorTier = TrustTier.Active,
            PriorAgentTiers = [new AgentPriorTier(Samples.NewId(), TrustTier.Trusted), new AgentPriorTier(Samples.NewId(), TrustTier.Probation)],
        };
        EnforcementAction bare = Samples.Enforcement(subject);

        // Act
        WriteOutcome created = await Storage.Enforcement.AppendAsync(action, Ct);
        WriteOutcome replay = await Storage.Enforcement.AppendAsync(action with { PriorAgentTiers = [.. action.PriorAgentTiers] }, Ct);
        WriteOutcome changed = await Storage.Enforcement.AppendAsync(action with { PriorAgentTiers = [action.PriorAgentTiers[0]] }, Ct);
        WriteOutcome changedVersion = await Storage.Enforcement.AppendAsync(action with { SubjectVersion = 3 }, Ct);
        WriteOutcome changedHash = await Storage.Enforcement.AppendAsync(action with { SubjectHash = Samples.Hash("other") }, Ct);
        await Storage.Enforcement.AppendAsync(bare, Ct);
        List<EnforcementAction> listed = await Equivalence.ReadAllAsync(t => Storage.Enforcement.ListAsync(subject, 10, t, Ct));

        // Assert
        created.ShouldBe(WriteOutcome.Created);
        replay.ShouldBe(WriteOutcome.AlreadyExists);
        changed.ShouldBe(WriteOutcome.Conflict);
        changedVersion.ShouldBe(WriteOutcome.Conflict);
        changedHash.ShouldBe(WriteOutcome.Conflict);
        listed.Count.ShouldBe(2);
        listed[1].ShouldBeEquivalentJson(action);
        listed[1].PriorAgentTiers.ShouldBe(action.PriorAgentTiers);
        listed[0].ShouldBeEquivalentJson(bare);
        listed[0].PriorTier.ShouldBeNull();
        listed[0].PriorAgentTiers.ShouldBeEmpty();
    }
}
