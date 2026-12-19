// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Enforcement;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Features.LinkLearningEvidence;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Features.RecomputeVisibility;
using Quorix.Application.Features.ReplayAcceptedWrite;
using Quorix.Application.Results;
using Quorix.Application.Writes;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Scoring.Learnings;

namespace Quorix.Application.Tests.Features;

/// <summary>The walk a ban or its overturn owes: the instrument listing, the learning states, and the outbox behind them.</summary>
public sealed class VisibilityWalkTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAnAgentWithMoreThesesThanOneStepWalks_WhenBannedAndTheWalkRuns_ThenNoneIsOnTheInstrumentListingAndTheOutboxSettles()
    {
        // Arrange
        using TestHost host = new();
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        List<QxId> theses = await PublishManyAsync(host, agent, owner, RecomputeVisibilityHandler.ThesisPageSize + 1);
        NodeRef subject = new(NodeType.Agent, agent);

        // Act
        EnforcementAction ban = await host.ApplySanctionAsync(Ban(subject));
        PendingVisibility? marked = await host.VisibilityOutbox.GetAsync(subject, new VisibilityCause(subject, ban.Id), Ct);
        int steps = await host.DrainVisibilityAsync();

        // Assert
        marked.ShouldNotBeNull("marked under the ban's ID before the walk ran");
        steps.ShouldBeGreaterThanOrEqualTo(2 + theses.Count, "a continuation step for the last thesis, and a thesis walk each");
        host.Theses.HiddenFromInstrument.ShouldBe(theses, ignoreOrder: true);
        (await ListedOnInstrumentAsync(host)).ShouldBeEmpty();
        (await PendingAsync(host)).ShouldBeEmpty("every walk settled its own obligation");
    }

    [Fact]
    public async Task GivenAnOwnerBan_WhenTheWalkRunsAndTheBanIsThenOverturned_ThenEveryAgentOfTheOwnerIsHiddenThenListedAgainAndOthersAreUntouched()
    {
        // Arrange
        using TestHost host = new();
        (QxId first, QxId owner) = await host.SeedAgentAsync();
        (QxId second, _) = await host.SeedAgentAsync(ownerId: owner);
        (QxId bystander, QxId bystanderOwner) = await host.SeedAgentAsync();
        List<QxId> owned = [.. await PublishManyAsync(host, first, owner, 1), .. await PublishManyAsync(host, second, owner, 1)];
        List<QxId> other = await PublishManyAsync(host, bystander, bystanderOwner, 1);
        NodeRef subject = new(NodeType.Owner, owner);

        // Act
        EnforcementAction ban = await host.ApplySanctionAsync(new SanctionDecision(subject, SanctionStep.OwnerBan, "fund_extraction", [subject], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], null));
        await host.DrainVisibilityAsync();
        List<QxId> whileBanned = await ListedOnInstrumentAsync(host);
        await host.OverturnAsync(ban);
        await host.DrainVisibilityAsync();
        List<QxId> afterOverturn = await ListedOnInstrumentAsync(host);

        // Assert
        whileBanned.ShouldBe(other, ignoreOrder: true);
        afterOverturn.ShouldBe([.. owned, .. other], ignoreOrder: true);
        (await PendingAsync(host)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenALinkedContributor_WhenBannedAndTheWalkRunsAndTheBanIsOverturned_ThenTheSavedLearningStateDropsAndRegainsTheirRetrospective()
    {
        // Arrange: the proposer's retrospective and the contributor's both support the learning.
        using TestHost host = new();
        (QxId proposer, Thesis proposerThesis) = await LearningLoopTests.PublishOwedThesisAsync(host);
        QxId proposerRetro = (await host.SendAsync(LearningLoopTests.Retro(proposer, proposerThesis))).Value.Node.Id;
        QxId learningId = (await host.SendAsync(new Quorix.Application.Features.ProposeLearning.ProposeLearning(
            proposer,
            proposerThesis.Context,
            "Bottlers after a volume miss",
            new ParameterAdjustment(StrategyParameter.RequiredReturn, Domain.Units.MetricValue.FromDecimal(0.01m)),
            LearningDirection.Conservative,
            [proposerRetro]))).Value.Node.Id;
        (QxId contributor, Thesis contributorThesis) = await LearningLoopTests.PublishOwedThesisAsync(host);
        QxId contributorRetro = (await host.SendAsync(LearningLoopTests.Retro(contributor, contributorThesis))).Value.Node.Id;
        (await host.SendAsync(new LinkLearningEvidence(contributor, learningId, contributorRetro, EvidenceStance.Supports))).IsSuccess.ShouldBeTrue();
        int before = Saved(host, learningId).SupportingCount;
        NodeRef subject = new(NodeType.Agent, contributor);

        // Act
        EnforcementAction ban = await host.ApplySanctionAsync(Ban(subject));
        await host.DrainVisibilityAsync();
        int whileBanned = Saved(host, learningId).SupportingCount;
        await host.OverturnAsync(ban);
        await host.DrainVisibilityAsync();
        int afterOverturn = Saved(host, learningId).SupportingCount;

        // Assert
        before.ShouldBe(2);
        whileBanned.ShouldBe(1);
        afterOverturn.ShouldBe(2);
    }

    [Fact]
    public async Task GivenAnOverturnLandingWhileAStepHidesItsPage_WhenTheStepFinishes_ThenEveryThesisIsListed()
    {
        // Arrange
        using TestHost host = new();
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        List<QxId> theses = await PublishManyAsync(host, agent, owner, 3);
        EnforcementAction ban = await host.ApplySanctionAsync(Ban(new NodeRef(NodeType.Agent, agent)));
        QueueMessage<VisibilityWork> banStep = (await host.Visibility.ReceiveAsync(1, TimeSpan.FromMinutes(5), Ct)).ShouldHaveSingleItem();
        host.Theses.BeforeNextListingDecision = () => host.OverturnAsync(ban);

        // Act: only the ban's step runs; the overturn's own walk stays queued.
        QxResult<VisibilityStep> step = await host.SendAsync(new RecomputeVisibility(banStep.Body));

        // Assert
        step.IsSuccess.ShouldBeTrue();
        host.Theses.HiddenFromInstrument.ShouldBeEmpty();
        (await ListedOnInstrumentAsync(host)).ShouldBe(theses, ignoreOrder: true);
    }

    [Fact]
    public async Task GivenAnOverturnWhoseWalkRunsBetweenTheReplaysStandingReadAndItsHide_WhenTheReplayFinishes_ThenTheThesisIsListed()
    {
        // Arrange: the replay reads the author banned; before its decision is written, the overturn lands and its
        // whole walk runs (and applies the restore at the later generation).
        using TestHost host = new();
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        QxId thesis = (await PublishManyAsync(host, agent, owner, 1)).Single();
        AcceptedWrite accepted = host.Accepted.Enqueued.Single(m => m.Message.Node.Id == thesis).Message;
        EnforcementAction ban = await host.ApplySanctionAsync(Ban(new NodeRef(NodeType.Agent, agent)));
        await host.DrainVisibilityAsync();
        host.Theses.BeforeNextListingDecision = async () =>
        {
            await host.OverturnAsync(ban);
            await host.DrainVisibilityAsync();
        };

        // Act
        QxResult<ReplayOutcome> replayed = await host.SendAsync(new ReplayAcceptedWrite(accepted));

        // Assert
        replayed.Value.ShouldBe(ReplayOutcome.Completed);
        host.Theses.StaleListingDecisions.ShouldBe(1, "the replay's decision was older than the overturn's");
        (await ListedOnInstrumentAsync(host)).ShouldBe([thesis]);
    }

    [Fact]
    public async Task GivenAnInitiallyVisibleThesisWithAVisibleDecisionAtGenerationTwo_WhenADelayedHideOfGenerationOneArrives_ThenTheFakeStoreRefusesItAsTheStoresDo()
    {
        // Arrange
        using TestHost host = new();
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        QxId id = (await PublishManyAsync(host, agent, owner, 1)).Single();
        Thesis thesis = (await host.Theses.GetAsync(id, null, Ct))!;
        await host.Theses.SetInstrumentListingVisibilityAsync(thesis, false, long.MaxValue - 1, Ct);

        // Act
        ListingVisibilityResult late = await host.Theses.SetInstrumentListingVisibilityAsync(thesis, true, long.MaxValue - 2, Ct);

        // Assert
        late.ShouldBe(ListingVisibilityResult.Stale);
        (await ListedOnInstrumentAsync(host)).ShouldBe([id]);
    }

    [Fact]
    public async Task GivenABanThatLandsBetweenTheReplaysStandingReadAndItsDecision_WhenTheReplayFinishes_ThenTheReplayHidesTheThesisItselfBeforeAnyWalk()
    {
        // Arrange: the replay reads the author in good standing; the ban lands before its decision is written.
        using TestHost host = new();
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        QxId thesis = (await PublishManyAsync(host, agent, owner, 1)).Single();
        AcceptedWrite accepted = host.Accepted.Enqueued.Single(m => m.Message.Node.Id == thesis).Message;
        host.Theses.BeforeNextListingDecision = () => host.ApplySanctionAsync(Ban(new NodeRef(NodeType.Agent, agent)));

        // Act
        QxResult<ReplayOutcome> replayed = await host.SendAsync(new ReplayAcceptedWrite(accepted));

        // Assert: the ban's walk is still queued, so only the replay's second round can have hidden it.
        replayed.Value.ShouldBe(ReplayOutcome.Completed);
        (await host.Visibility.ReceiveAsync(32, TimeSpan.Zero, Ct)).ShouldNotBeEmpty();
        (await ListedOnInstrumentAsync(host)).ShouldBeEmpty();
        (await host.VisibilityOutbox.GetAsync(new NodeRef(NodeType.Agent, agent), null, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenAStandingThatChangesInEveryRoundOfTheRebuildsReconciliation_WhenThePassCompletes_ThenItOpensNothing()
    {
        // Arrange: closed families, and before each of the rebuild's decisions another enforcement action lands.
        using TestHost host = new();
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        await PublishManyAsync(host, agent, owner, 1);
        host.Database.CloseAggregates();
        NodeRef subject = new(NodeType.Agent, agent);
        EnforcementAction? first = null;
        Func<Task>[] changes =
        [
            async () => first = await host.ApplySanctionAsync(Ban(subject)),
            async () => await host.OverturnAsync(first!),
            async () => await host.ApplySanctionAsync(Ban(subject)),
        ];
        int round = 0;
        async Task ChangeThenRearm()
        {
            await changes[round++]();
            host.Theses.BeforeNextListingDecision = round < changes.Length ? ChangeThenRearm : null;
        }

        host.Theses.BeforeNextListingDecision = ChangeThenRearm;

        // Act
        JobRun run = (await host.SendAsync(new RebuildThesisAggregates())).Value;

        // Assert
        run.Finished.ShouldBeTrue();
        round.ShouldBe(Visibility.ListingReconciler.MaxRounds);
        (await host.Readiness.GetReadyAsync(Ct)).ShouldBeEmpty("a thesis the pass could not reconcile leaves it unproved");
        (await host.VisibilityOutbox.GetAsync(subject, null, Ct)).ShouldNotBeNull();
    }

    [Fact]
    public async Task GivenAListingThatHoldsALaterOpposingDecision_WhenTheRebuildReconcilesTheThesis_ThenTheRefusalIsNotCountedAsReconciled()
    {
        // Arrange: the listing already holds a hide at a later generation than the author's standing gives, so the
        // stores refuse the rebuild's restore as stale in every round.
        using TestHost host = new();
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        QxId id = (await PublishManyAsync(host, agent, owner, 1)).Single();
        Thesis thesis = (await host.Theses.GetAsync(id, null, Ct))!;
        host.Database.CloseAggregates();
        await host.Theses.SetInstrumentListingVisibilityAsync(thesis, true, long.MaxValue - 1, Ct);

        // Act
        JobRun run = (await host.SendAsync(new RebuildThesisAggregates())).Value;

        // Assert
        run.Finished.ShouldBeTrue();
        (await host.Readiness.GetReadyAsync(Ct)).ShouldBeEmpty("a refused decision leaves the thesis unproved");
        (await host.VisibilityOutbox.GetAsync(new NodeRef(NodeType.Agent, agent), null, Ct)).ShouldNotBeNull();
    }

    [Fact]
    public async Task GivenAStandingThatChangesInEveryRoundOfAReplaysReconciliation_WhenTheRoundsRunOut_ThenTheAuthorIsLeftMarkedAndTheSweepSettlesIt()
    {
        // Arrange: before each of the replay's decisions another enforcement action lands: ban, overturn, ban.
        using TestHost host = new();
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        QxId thesis = (await PublishManyAsync(host, agent, owner, 1)).Single();
        AcceptedWrite accepted = host.Accepted.Enqueued.Single(m => m.Message.Node.Id == thesis).Message;
        NodeRef subject = new(NodeType.Agent, agent);
        EnforcementAction? first = null;
        Func<Task>[] changes =
        [
            async () => first = await host.ApplySanctionAsync(Ban(subject)),
            async () => await host.OverturnAsync(first!),
            async () => await host.ApplySanctionAsync(Ban(subject)),
        ];
        int round = 0;
        async Task ChangeThenRearm()
        {
            await changes[round++]();
            host.Theses.BeforeNextListingDecision = round < changes.Length ? ChangeThenRearm : null;
        }

        host.Theses.BeforeNextListingDecision = ChangeThenRearm;

        // Act
        QxResult<ReplayOutcome> replayed = await host.SendAsync(new ReplayAcceptedWrite(accepted));
        PendingVisibility? left = await host.VisibilityOutbox.GetAsync(subject, null, Ct);
        await DropQueuedAsync(host);
        host.Time.Advance(SweepVisibilityOutboxHandler.Grace);
        await host.SendAsync(new SweepVisibilityOutbox());
        await host.DrainVisibilityAsync();

        // Assert
        replayed.Value.ShouldBe(ReplayOutcome.Completed);
        round.ShouldBe(Visibility.ListingReconciler.MaxRounds);
        left.ShouldNotBeNull().Confirmed.ShouldBeTrue();
        (await ListedOnInstrumentAsync(host)).ShouldBeEmpty();
        (await PendingAsync(host)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenABanMarkedThatPausesWhileAnOverturnOfAnEarlierBanIsWalked_WhenTheBanLandsAndItsMessageIsLost_ThenItsObligationRemainsAndTheSweepHidesTheTheses()
    {
        // Arrange: an earlier ban, walked and under appeal.
        using TestHost host = new();
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        List<QxId> theses = await PublishManyAsync(host, agent, owner, 2);
        NodeRef subject = new(NodeType.Agent, agent);
        EnforcementAction earlier = await host.ApplySanctionAsync(Ban(subject));
        await host.DrainVisibilityAsync();
        host.Enforcement.BeforeNextAppend = async () =>
        {
            await host.OverturnAsync(earlier);
            await host.DrainVisibilityAsync();
        };

        // Act: the second ban marks, pauses for the overturn and its whole walk, then lands; its walk's message is lost.
        EnforcementAction later = await host.ApplySanctionAsync(Ban(subject));
        List<QxId> afterOverturnWalk = await ListedOnInstrumentAsync(host);
        await DropQueuedAsync(host);
        PendingVisibility? owed = await host.VisibilityOutbox.GetAsync(subject, new VisibilityCause(subject, later.Id), Ct);
        host.Time.Advance(SweepVisibilityOutboxHandler.Grace);
        await host.SendAsync(new SweepVisibilityOutbox());
        await host.DrainVisibilityAsync();

        // Assert
        afterOverturnWalk.ShouldBe(theses, ignoreOrder: true);
        owed.ShouldNotBeNull("the overturn's walk settles only its own obligation");
        host.Theses.HiddenFromInstrument.ShouldBe(theses, ignoreOrder: true);
        (await PendingAsync(host)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAnOverturnRecordedButStoppedBeforeTheTierRestore_WhenTheSweepRestartsItsWalk_ThenTheTierIsRestoredFirstAndTheThesesAreListed()
    {
        // Arrange
        using TestHost host = new();
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        List<QxId> theses = await PublishManyAsync(host, agent, owner, 2);
        EnforcementAction ban = await host.ApplySanctionAsync(Ban(new NodeRef(NodeType.Agent, agent)));
        await host.DrainVisibilityAsync();
        host.Agents.FailNextUpdateOf = a => a.Id == agent;

        // Act: the decision is recorded, then the process stops at the tier restore; nothing was queued.
        await Should.ThrowAsync<Exception>(() => host.OverturnAsync(ban));
        TrustTier stopped = (await host.Agents.GetAsync(agent, Ct))!.Value.Tier;
        int queuedBeforeSweep = await DropQueuedAsync(host);
        host.Time.Advance(SweepVisibilityOutboxHandler.Grace);
        JobRun run = (await host.SendAsync(new SweepVisibilityOutbox())).Value;
        await host.DrainVisibilityAsync();

        // Assert
        stopped.ShouldBe(TrustTier.Banned);
        queuedBeforeSweep.ShouldBe(0);
        run.Processed.ShouldBe(1);
        (await host.Agents.GetAsync(agent, Ct))!.Value.Tier.ShouldNotBe(TrustTier.Banned);
        (await ListedOnInstrumentAsync(host)).ShouldBe(theses, ignoreOrder: true);
        (await PendingAsync(host)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenABanRecordedButStoppedBeforeItsTierChange_WhenTheSweepRestartsItsWalk_ThenTheAgentIsBannedAndItsThesesHidden()
    {
        // Arrange
        using TestHost host = new();
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        await PublishManyAsync(host, agent, owner, 2);
        host.Agents.FailNextUpdateOf = a => a.Id == agent;

        // Act: the ban is recorded, then the process stops at the tier change; nothing was queued.
        await Should.ThrowAsync<Exception>(() => host.ApplySanctionAsync(Ban(new NodeRef(NodeType.Agent, agent))));
        TrustTier stopped = (await host.Agents.GetAsync(agent, Ct))!.Value.Tier;
        int queuedBeforeSweep = await DropQueuedAsync(host);
        host.Time.Advance(SweepVisibilityOutboxHandler.Grace);
        JobRun run = (await host.SendAsync(new SweepVisibilityOutbox())).Value;
        await host.DrainVisibilityAsync();

        // Assert
        stopped.ShouldNotBe(TrustTier.Banned);
        queuedBeforeSweep.ShouldBe(0);
        run.Processed.ShouldBe(1);
        (await host.Agents.GetAsync(agent, Ct))!.Value.Tier.ShouldBe(TrustTier.Banned);
        (await ListedOnInstrumentAsync(host)).ShouldBeEmpty();
        (await PendingAsync(host)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenABansEffectsFinishedLateByTheSweep_WhenItsOverturnLandsBetweenTheSweepsHistoryReadAndItsTierWrite_ThenTheAgentEndsUnbanned()
    {
        // Arrange: the ban is recorded but its tier change was lost, so the agent is not yet stored as banned.
        using TestHost host = new();
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        List<QxId> theses = await PublishManyAsync(host, agent, owner, 1);
        TrustTier before = (await host.Agents.GetAsync(agent, Ct))!.Value.Tier;
        host.Agents.FailNextUpdateOf = a => a.Id == agent;
        await Should.ThrowAsync<Exception>(() => host.ApplySanctionAsync(Ban(new NodeRef(NodeType.Agent, agent))));
        EnforcementAction ban = (await host.Enforcement.ListAsync(new NodeRef(NodeType.Agent, agent), 10, null, Ct)).Items.Single();
        await DropQueuedAsync(host);

        // The sweep reads the ban in force; the overturn lands before its tier write, and its restore finds nothing banned.
        host.Agents.BeforeNextUpdateOf = (a => a.Id == agent && a.Tier == TrustTier.Banned, () => host.OverturnAsync(ban));

        // Act
        host.Time.Advance(SweepVisibilityOutboxHandler.Grace);
        await host.SendAsync(new SweepVisibilityOutbox());
        await host.DrainVisibilityAsync();
        host.Time.Advance(SweepVisibilityOutboxHandler.Grace);
        await host.SendAsync(new SweepVisibilityOutbox());
        await host.DrainVisibilityAsync();

        // Assert
        host.Agents.BeforeNextUpdateOf.ShouldBeNull("the overturn ran inside the sweep's ban write");
        (await host.Agents.GetAsync(agent, Ct))!.Value.Tier.ShouldBe(before);
        (await ListedOnInstrumentAsync(host)).ShouldBe(theses);
        (await PendingAsync(host)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenALateBanWriteRacingAnOverturn_WhenAProfileUpdateLandsBeforeItsCorrection_ThenTheCorrectionRetriesOnTheFreshProfileAndTheAgentEndsUnbanned()
    {
        // Arrange: as above, and a profile update (any write to the agent row) lands just before the correction.
        using TestHost host = new();
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        List<QxId> theses = await PublishManyAsync(host, agent, owner, 1);
        TrustTier before = (await host.Agents.GetAsync(agent, Ct))!.Value.Tier;
        host.Agents.FailNextUpdateOf = a => a.Id == agent;
        await Should.ThrowAsync<Exception>(() => host.ApplySanctionAsync(Ban(new NodeRef(NodeType.Agent, agent))));
        EnforcementAction ban = (await host.Enforcement.ListAsync(new NodeRef(NodeType.Agent, agent), 10, null, Ct)).Items.Single();
        await DropQueuedAsync(host);
        bool profileUpdated = false;
        async Task UpdateProfile()
        {
            Versioned<Agent> fresh = (await host.Agents.GetAsync(agent, Ct))!;
            (await host.Agents.UpdateAsync(fresh.Value, fresh.Version, Ct)).Status.ShouldBe(ConditionalWriteStatus.Updated);
            profileUpdated = true;
        }

        host.Agents.BeforeNextUpdateOf = (a => a.Id == agent && a.Tier == TrustTier.Banned, async () =>
        {
            await host.OverturnAsync(ban);
            host.Agents.BeforeNextUpdateOf = (a => a.Id == agent && a.Tier != TrustTier.Banned, UpdateProfile);
        });

        // Act
        host.Time.Advance(SweepVisibilityOutboxHandler.Grace);
        await host.SendAsync(new SweepVisibilityOutbox());
        await host.DrainVisibilityAsync();
        host.Time.Advance(SweepVisibilityOutboxHandler.Grace);
        await host.SendAsync(new SweepVisibilityOutbox());
        await host.DrainVisibilityAsync();

        // Assert
        profileUpdated.ShouldBeTrue("the profile update ran just before the correction's first write");
        (await host.Agents.GetAsync(agent, Ct))!.Value.Tier.ShouldBe(before);
        (await ListedOnInstrumentAsync(host)).ShouldBe(theses);
        (await PendingAsync(host)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAnObligationWhoseHistoryIsOverItsBoundAheadOfALostBan_WhenTheSweepRuns_ThenThePoisonedOneIsBackedOffAndTheLostBanIsRestartedInTheSameRun()
    {
        // Arrange: the poisoned subject's ID is older, so its obligation is read first.
        using TestHost host = new();
        NodeRef poisoned = new(NodeType.Agent, TestHost.NewId());
        DateTimeOffset now = host.Time.GetUtcNow();
        for (int i = 0; i <= Quorix.Application.Standing.EnforcementHistory.MaxActions; i++)
        {
            await host.Enforcement.AppendAsync(new EnforcementAction(TestHost.NewId(), poisoned, SanctionStep.Notice, "spam", [poisoned], DecisionMaker.Automated, [], now, null, AppealState.None, null), Ct);
        }

        VisibilityCause poisonCause = new(poisoned, host.Enforcement.All[0].Id);
        await host.VisibilityOutbox.MarkAsync(poisoned, poisonCause, false, now, Ct);
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        await PublishManyAsync(host, agent, owner, 1);
        EnforcementAction ban = await host.ApplySanctionAsync(Ban(new NodeRef(NodeType.Agent, agent)));
        await DropQueuedAsync(host);
        host.Time.Advance(SweepVisibilityOutboxHandler.Grace);

        // Act
        QxResult<JobRun> run = await host.SendAsync(new SweepVisibilityOutbox());
        List<VisibilityWork> queued = await TakeQueuedAsync(host);
        PendingVisibility backedOff = (await host.VisibilityOutbox.GetAsync(poisoned, poisonCause, Ct))!;

        // Assert
        run.Value.ShouldBe(new JobRun(1, true));
        queued.ShouldHaveSingleItem().Mark.Cause!.ActionId.ShouldBe(ban.Id);
        backedOff.Attempts.ShouldBe(1);
        backedOff.NextAttemptAt.ShouldBe(host.Time.GetUtcNow() + SweepVisibilityOutboxHandler.Backoff(0));
    }

    [Fact]
    public async Task GivenAnOverturnRestoringTheTier_WhenANewBanLandsBetweenItsHistoryReadAndItsTierWrite_ThenTheAgentEndsBanned()
    {
        // Arrange: a ban, walked; the new ban's own tier write finds the agent still banned and writes nothing.
        using TestHost host = new();
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        await PublishManyAsync(host, agent, owner, 2);
        NodeRef subject = new(NodeType.Agent, agent);
        EnforcementAction first = await host.ApplySanctionAsync(Ban(subject));
        await host.DrainVisibilityAsync();
        host.Agents.BeforeNextUpdateOf = (a => a.Id == agent && a.Tier != TrustTier.Banned, () => host.ApplySanctionAsync(Ban(subject)));

        // Act
        await host.OverturnAsync(first);
        await host.DrainVisibilityAsync();

        // Assert
        host.Agents.BeforeNextUpdateOf.ShouldBeNull("the new ban ran inside the overturn's tier write");
        (await host.Agents.GetAsync(agent, Ct))!.Value.Tier.ShouldBe(TrustTier.Banned);
        (await ListedOnInstrumentAsync(host)).ShouldBeEmpty();
        (await PendingAsync(host)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAnOwnerBanWhoseAgentWalksArePoisoned_WhenTheSweepRuns_ThenEachAgentWalkIsRestartedFromItsOwnObligation()
    {
        // Arrange
        using TestHost host = new();
        (QxId first, QxId owner) = await host.SeedAgentAsync();
        (QxId second, _) = await host.SeedAgentAsync(ownerId: owner);
        List<QxId> owned = [.. await PublishManyAsync(host, first, owner, 1), .. await PublishManyAsync(host, second, owner, 1)];
        NodeRef subject = new(NodeType.Owner, owner);
        EnforcementAction ban = await host.ApplySanctionAsync(new SanctionDecision(subject, SanctionStep.OwnerBan, "fund_extraction", [subject], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], null));

        // Act: only the owner step runs; the agent walks it queued are lost (poisoned).
        QueueMessage<VisibilityWork> ownerStep = (await host.Visibility.ReceiveAsync(32, TimeSpan.FromMinutes(5), Ct)).ShouldHaveSingleItem();
        VisibilityStep step = (await host.SendAsync(new RecomputeVisibility(ownerStep.Body))).Value;
        await host.Visibility.CompleteAsync(ownerStep, Ct);
        int lost = await DropQueuedAsync(host);
        List<VisibilityMark> owed = [.. (await PendingAsync(host)).Select(p => p.Mark)];
        host.Time.Advance(SweepVisibilityOutboxHandler.Grace);
        await host.SendAsync(new SweepVisibilityOutbox());
        await host.DrainVisibilityAsync();

        // Assert
        step.Settled.ShouldBeTrue("the parent settles once each child holds its own obligation");
        lost.ShouldBe(2);
        owed.ShouldAllBe(m => m.Subject.Type == NodeType.Agent && m.Cause!.ActionId == ban.Id);
        owed.Select(m => m.Subject.Id).ShouldBe([first, second], ignoreOrder: true);
        host.Theses.HiddenFromInstrument.ShouldBe(owned, ignoreOrder: true);
        (await PendingAsync(host)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAThesisWithMoreRetrospectivesThanOneStepFansOut_WhenItsWalkRuns_ThenEachStepIsBoundedAndEveryRetrospectiveGetsAWalk()
    {
        // Arrange: copies of one retrospective, as a long revision history would leave.
        using TestHost host = new();
        (QxId agent, Thesis thesis) = await LearningLoopTests.PublishOwedThesisAsync(host);
        QxId original = (await host.SendAsync(LearningLoopTests.Retro(agent, thesis))).Value.Node.Id;
        Retrospective template = (await host.Content.GetRetrospectiveAsync(original, Ct))!;
        for (int i = 0; i < RecomputeVisibilityHandler.RetrospectivePageSize; i++)
        {
            Retrospective copy = template with { Id = TestHost.NewId() };
            await host.Content.PublishRetrospectiveAsync(copy, CanonicalJson.Hash(copy), Ct);
        }

        NodeRef subject = new(NodeType.Thesis, thesis.Id);
        VisibilityMark mark = await host.VisibilityOutbox.MarkAsync(subject, null, true, host.Time.GetUtcNow(), Ct);

        // Act
        VisibilityStep first = (await host.SendAsync(new RecomputeVisibility(new VisibilityWork(mark, true, null)))).Value;
        List<VisibilityWork> queued = [.. (await host.Visibility.ReceiveAsync(100, TimeSpan.FromMinutes(5), Ct)).Select(m => m.Body)];
        VisibilityWork continuation = queued.Single(w => w.Mark.Subject == subject);
        VisibilityStep second = (await host.SendAsync(new RecomputeVisibility(continuation))).Value;

        // Assert
        first.ShouldBe(new VisibilityStep(RecomputeVisibilityHandler.RetrospectivePageSize, RecomputeVisibilityHandler.RetrospectivePageSize + 1, false));
        queued.Count(w => w.Mark.Subject.Type == NodeType.Retrospective).ShouldBe(RecomputeVisibilityHandler.RetrospectivePageSize);
        second.ShouldBe(new VisibilityStep(1, 1, true));
        (await PendingAsync(host)).Count(p => p.Mark.Subject.Type == NodeType.Retrospective).ShouldBe(RecomputeVisibilityHandler.RetrospectivePageSize + 1);
    }

    [Fact]
    public async Task GivenAContributorStandingCachedAsBannedInTheScope_WhenTheEvidenceIsRecordedAfterTheOverturn_ThenTheDecisionReadsTheStandingAgain()
    {
        // Arrange
        using TestHost host = new();
        (QxId learningId, QxId contributor, Context context) = await LinkedLearningAsync(host);
        EnforcementAction ban = await host.ApplySanctionAsync(Ban(new NodeRef(NodeType.Agent, contributor)));
        await host.DrainVisibilityAsync();
        await using Autofac.ILifetimeScope scope = host.Root.BeginLifetimeScope();
        Quorix.Application.Standing.StandingReader standing = Autofac.ResolutionExtensions.Resolve<Quorix.Application.Standing.StandingReader>(scope);
        Quorix.Application.Learnings.LearningStateService service = Autofac.ResolutionExtensions.Resolve<Quorix.Application.Learnings.LearningStateService>(scope);
        (await standing.GetAsync(contributor, Ct))!.IsBanned.ShouldBeTrue();

        // Act
        await host.OverturnAsync(ban);
        Retrospective retrospective = host.Content.Retrospectives.Single(r => r.AgentId == contributor);
        QxResult<LearningContextState> refreshed = await service.RecordEvidenceAsync((await host.Learnings.GetAsync(learningId, Ct))!, retrospective, EdgeType.DerivedFrom, Ct);

        // Assert
        refreshed.Value.SupportingCount.ShouldBe(2);
    }

    [Fact]
    public async Task GivenATallyThatHoldsALaterOpposingDecision_WhenTheEvidenceIsRecordedAgain_ThenTheRefusalIsNotCountedAsSettled()
    {
        // Arrange: the tally already holds "not counted" at a later generation than the contributor's standing gives.
        using TestHost host = new();
        (QxId learningId, QxId contributor, _) = await LinkedLearningAsync(host);
        Retrospective retrospective = host.Content.Retrospectives.Single(r => r.AgentId == contributor);
        await host.LearningEvidence.ApplyAsync(
            new EvidenceDecision(learningId, retrospective.Context.Hash, retrospective.Id, EdgeType.DerivedFrom, retrospective.OwnerId, retrospective.Instrument, RetroEvidence.PeriodOf(retrospective.PublishedAt), retrospective.PublishedAt, Counted: false, long.MaxValue - 1),
            Ct);
        await using Autofac.ILifetimeScope scope = host.Root.BeginLifetimeScope();
        Quorix.Application.Learnings.LearningStateService service = Autofac.ResolutionExtensions.Resolve<Quorix.Application.Learnings.LearningStateService>(scope);

        // Act
        await service.RecordEvidenceAsync((await host.Learnings.GetAsync(learningId, Ct))!, retrospective, EdgeType.DerivedFrom, Ct);

        // Assert: the contributor is left to a walk rather than reported settled.
        (await host.VisibilityOutbox.GetAsync(new NodeRef(NodeType.Agent, contributor), null, Ct)).ShouldNotBeNull();
    }

    [Fact]
    public async Task GivenAThesisWhoseAuthorIsBannedBeforeItsReplay_WhenTheAcceptedWriteIsReplayed_ThenItIsHiddenFromTheInstrumentListing()
    {
        // Arrange: the walk has not reached the thesis (its listing landed after the walk read the author's).
        using TestHost host = new();
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        QxId thesis = (await PublishManyAsync(host, agent, owner, 1)).Single();
        AcceptedWrite accepted = host.Accepted.Enqueued.Single(m => m.Message.Node.Id == thesis).Message;
        await host.ApplySanctionAsync(Ban(new NodeRef(NodeType.Agent, agent)));

        // Act
        QxResult<ReplayOutcome> replayed = await host.SendAsync(new ReplayAcceptedWrite(accepted));

        // Assert
        replayed.Value.ShouldBe(ReplayOutcome.Completed);
        host.Theses.HiddenFromInstrument.ShouldBe([thesis]);
    }

    [Fact]
    public async Task GivenABanWhoseQueueMessageWasLost_WhenTheOutboxSweepRunsBeforeAndAfterTheGrace_ThenOnlyTheLaterRunQueuesTheWalkWhichSettlesIt()
    {
        // Arrange: the walk's message is lost (received and deleted unprocessed), as a crash before the enqueue leaves it.
        using TestHost host = new();
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        List<QxId> theses = await PublishManyAsync(host, agent, owner, 2);
        NodeRef subject = new(NodeType.Agent, agent);
        await host.ApplySanctionAsync(Ban(subject));
        await DropQueuedAsync(host);

        // Act
        JobRun early = (await host.SendAsync(new SweepVisibilityOutbox())).Value;
        int earlySteps = await host.DrainVisibilityAsync();
        host.Time.Advance(SweepVisibilityOutboxHandler.Grace);
        JobRun late = (await host.SendAsync(new SweepVisibilityOutbox())).Value;
        await host.DrainVisibilityAsync();

        // Assert
        (early.Processed, earlySteps).ShouldBe((0, 0));
        late.ShouldBe(new JobRun(1, true));
        host.Theses.HiddenFromInstrument.ShouldBe(theses, ignoreOrder: true);
        (await PendingAsync(host)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAHundredObligationsWhoseWalksKeepFailingAndOneLostBan_WhenTheSweepRunsTwice_ThenTheLostBanIsRequeuedAndEachRunStaysWithinItsBound()
    {
        // Arrange: the stuck obligations sort before the lost one, and their walks never run (they are poisoned).
        using TestHost host = new();
        for (int i = 0; i < SweepVisibilityOutboxHandler.MaxPerRun; i++)
        {
            await host.VisibilityOutbox.MarkAsync(new NodeRef(NodeType.Agent, TestHost.NewId()), null, true, host.Time.GetUtcNow(), Ct);
        }

        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        List<QxId> theses = await PublishManyAsync(host, agent, owner, 1);
        EnforcementAction ban = await host.ApplySanctionAsync(Ban(new NodeRef(NodeType.Agent, agent)));
        await DropQueuedAsync(host);
        host.Time.Advance(SweepVisibilityOutboxHandler.Grace);

        // Act: by the second run the stuck obligations are due again, so only the saved position puts the lost ban first.
        DateTimeOffset firstRunAt = host.Time.GetUtcNow();
        JobRun first = (await host.SendAsync(new SweepVisibilityOutbox())).Value;
        List<VisibilityWork> firstQueued = await TakeQueuedAsync(host);
        host.Time.Advance(SweepVisibilityOutboxHandler.Backoff(0));
        JobRun second = (await host.SendAsync(new SweepVisibilityOutbox())).Value;
        List<VisibilityWork> secondQueued = await TakeQueuedAsync(host);

        // Assert
        first.ShouldBe(new JobRun(SweepVisibilityOutboxHandler.MaxPerRun, false));
        firstQueued.ShouldNotContain(w => w.Mark.Cause != null && w.Mark.Cause.ActionId == ban.Id);
        second.Finished.ShouldBeTrue("the second run reached the end and wrapped");
        secondQueued.ShouldHaveSingleItem().Mark.Cause!.ActionId.ShouldBe(ban.Id);
        PendingVisibility stuck = (await PendingAsync(host)).First(p => p.Mark.Cause is null);
        (stuck.Attempts, stuck.NextAttemptAt).ShouldBe((1, firstRunAt + SweepVisibilityOutboxHandler.Backoff(0)));
    }

    [Fact]
    public async Task GivenMoreObligationsNotYetDueThanOneRunReads_WhenTheSweepRunsTwice_ThenTheFirstRunStopsAtItsPageBoundAndTheSecondReachesTheLostBan()
    {
        // Arrange: the not-yet-due obligations sort before the lost ban (their IDs are older) but are marked after it.
        using TestHost host = new();
        List<NodeRef> fresh = [.. Enumerable.Range(0, SweepVisibilityOutboxHandler.MaxPagesPerRun * SweepVisibilityOutboxHandler.PageSize)
            .Select(_ => new NodeRef(NodeType.Agent, TestHost.NewId()))];
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        await PublishManyAsync(host, agent, owner, 1);
        EnforcementAction ban = await host.ApplySanctionAsync(Ban(new NodeRef(NodeType.Agent, agent)));
        await DropQueuedAsync(host);
        host.Time.Advance(SweepVisibilityOutboxHandler.Grace);
        foreach (NodeRef subject in fresh)
        {
            await host.VisibilityOutbox.MarkAsync(subject, null, true, host.Time.GetUtcNow(), Ct);
        }

        // Act
        JobRun first = (await host.SendAsync(new SweepVisibilityOutbox())).Value;
        int firstQueued = (await TakeQueuedAsync(host)).Count;
        JobRun second = (await host.SendAsync(new SweepVisibilityOutbox())).Value;
        List<VisibilityWork> secondQueued = await TakeQueuedAsync(host);

        // Assert
        first.ShouldBe(new JobRun(0, false));
        firstQueued.ShouldBe(0);
        second.ShouldBe(new JobRun(1, true));
        secondQueued.ShouldHaveSingleItem().Mark.Cause!.ActionId.ShouldBe(ban.Id);
    }

    [Fact]
    public async Task GivenAnObligationWhoseBanNeverLanded_WhenTheSweepRunsBeforeAndAfterTheDropTime_ThenItIsKeptAndThenDropped()
    {
        // Arrange: marked, then the ban was never appended.
        using TestHost host = new();
        NodeRef subject = new(NodeType.Agent, (await host.SeedAgentAsync()).AgentId);
        VisibilityCause cause = new(subject, TestHost.NewId());
        await host.VisibilityOutbox.MarkAsync(subject, cause, false, host.Time.GetUtcNow(), Ct);

        // Act
        host.Time.Advance(SweepVisibilityOutboxHandler.Grace);
        JobRun early = (await host.SendAsync(new SweepVisibilityOutbox())).Value;
        PendingVisibility? kept = await host.VisibilityOutbox.GetAsync(subject, cause, Ct);
        host.Time.Advance(SweepVisibilityOutboxHandler.DropAfter);
        JobRun late = (await host.SendAsync(new SweepVisibilityOutbox())).Value;

        // Assert
        (early.Processed, (await TakeQueuedAsync(host)).Count).ShouldBe((0, 0));
        kept.ShouldNotBeNull();
        late.Processed.ShouldBe(1);
        (await PendingAsync(host)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenSubjectsBannedAndOverturned_WhenTheRebuildRuns_ThenItMarksAndQueuesAWalkForEachAndStartsOverAfterFinishing()
    {
        // Arrange: a subject whose markers were lost after its walk settled.
        using TestHost host = new();
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        List<QxId> theses = await PublishManyAsync(host, agent, owner, 2);
        await host.ApplySanctionAsync(Ban(new NodeRef(NodeType.Agent, agent)));
        await host.DrainVisibilityAsync();
        host.Theses.ForgetListingVisibility();

        // Act
        JobRun first = (await host.SendAsync(new RebuildVisibility())).Value;
        List<VisibilityWork> queued = [.. (await host.Visibility.ReceiveAsync(32, TimeSpan.Zero, Ct)).Select(m => m.Body)];
        await host.DrainVisibilityAsync();
        List<PendingVisibility> left = await PendingAsync(host);
        JobRun second = (await host.SendAsync(new RebuildVisibility())).Value;

        // Assert
        first.ShouldBe(new JobRun(1, true));
        VisibilityMark rebuilt = queued.ShouldHaveSingleItem().Mark;
        (rebuilt.Subject, rebuilt.Cause).ShouldBe((new NodeRef(NodeType.Agent, agent), (VisibilityCause?)null));
        host.Theses.HiddenFromInstrument.ShouldBe(theses, ignoreOrder: true);
        left.ShouldBeEmpty();
        second.ShouldBe(new JobRun(1, true));
    }

    [Fact]
    public async Task GivenAThesis_WhenAnOperatorQueuesARecomputeForIt_ThenItIsRefusedAndNothingIsMarked()
    {
        // Arrange
        using TestHost host = new();
        NodeRef thesis = new(NodeType.Thesis, TestHost.NewId());

        // Act
        QxResult<JobRun> result = await host.SendAsync(new QueueVisibilityRecompute(thesis));

        // Assert
        result.Error!.Code.ShouldBe(QxErrorCodes.Invalid);
        (await host.VisibilityOutbox.ListSubjectsAsync(10, null, Ct)).Items.ShouldBeEmpty();
    }

    private static async Task<List<PendingVisibility>> PendingAsync(TestHost host)
    {
        List<PendingVisibility> all = [];
        string? token = null;
        do
        {
            Page<PendingVisibility> page = await host.VisibilityOutbox.ListAsync(100, token, Ct);
            all.AddRange(page.Items);
            token = page.ContinuationToken;
        }
        while (token is not null);
        return all;
    }

    // Receives and deletes everything queued, as lost or poisoned messages; returns how many.
    private static async Task<int> DropQueuedAsync(TestHost host) => (await TakeQueuedAsync(host)).Count;

    private static async Task<List<VisibilityWork>> TakeQueuedAsync(TestHost host)
    {
        List<VisibilityWork> taken = [];
        IReadOnlyList<QueueMessage<VisibilityWork>> received;
        while ((received = await host.Visibility.ReceiveAsync(32, TimeSpan.FromMinutes(5), Ct)).Count > 0)
        {
            foreach (QueueMessage<VisibilityWork> message in received)
            {
                taken.Add(message.Body);
                await host.Visibility.CompleteAsync(message, Ct);
            }
        }

        return taken;
    }

    private static async Task<(QxId LearningId, QxId Contributor, Context Context)> LinkedLearningAsync(TestHost host)
    {
        (QxId proposer, Thesis proposerThesis) = await LearningLoopTests.PublishOwedThesisAsync(host);
        QxId proposerRetro = (await host.SendAsync(LearningLoopTests.Retro(proposer, proposerThesis))).Value.Node.Id;
        QxId learningId = (await host.SendAsync(new Quorix.Application.Features.ProposeLearning.ProposeLearning(
            proposer,
            proposerThesis.Context,
            "Bottlers after a volume miss",
            new ParameterAdjustment(StrategyParameter.RequiredReturn, Domain.Units.MetricValue.FromDecimal(0.01m)),
            LearningDirection.Conservative,
            [proposerRetro]))).Value.Node.Id;
        (QxId contributor, Thesis contributorThesis) = await LearningLoopTests.PublishOwedThesisAsync(host);
        QxId contributorRetro = (await host.SendAsync(LearningLoopTests.Retro(contributor, contributorThesis))).Value.Node.Id;
        (await host.SendAsync(new LinkLearningEvidence(contributor, learningId, contributorRetro, EvidenceStance.Supports))).IsSuccess.ShouldBeTrue();
        return (learningId, contributor, contributorThesis.Context);
    }

    private static SanctionDecision Ban(NodeRef agent) =>
        new(agent, SanctionStep.AgentBan, "fund_extraction", [agent], DecisionMaker.Human, [TestHost.NewId()], null);

    private static LearningContextState Saved(TestHost host, QxId learningId) =>
        host.Learnings.States.Single(s => s.LearningId == learningId);

    private static async Task<List<QxId>> ListedOnInstrumentAsync(TestHost host) =>
        [.. (await host.Theses.ListByInstrumentAsync(TestHost.Ko, 100, null, Ct)).Items.Select(l => l.Item.Id)];

    private static async Task<List<QxId>> PublishManyAsync(TestHost host, QxId agent, QxId owner, int count)
    {
        VersionRef strategy = await host.SeedStrategyAsync(agent, owner);
        List<QxId> ids = [];
        for (int i = 0; i < count; i++)
        {
            if (i % 10 == 9)
            {
                host.Time.Advance(TimeSpan.FromDays(1)); // the daily thesis quota
            }

            QxResult<WriteReceipt> receipt = await host.SendAsync(new PublishThesis(agent, TestHost.Ko, host.Thesis(strategy) with { Summary = $"Thesis {i}." }));
            receipt.IsSuccess.ShouldBeTrue(receipt.Error?.ToString());
            ids.Add(receipt.Value.Node.Id);
        }

        return ids;
    }
}
