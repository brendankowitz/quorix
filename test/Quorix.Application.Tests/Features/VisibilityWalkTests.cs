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
        await host.ApplySanctionAsync(Ban(subject));
        PendingVisibility? marked = await host.VisibilityOutbox.GetAsync(subject, Ct);
        int steps = await host.DrainVisibilityAsync();

        // Assert
        marked.ShouldNotBeNull("marked before the walk ran");
        steps.ShouldBeGreaterThanOrEqualTo(2, "a continuation step for the last thesis");
        host.Theses.HiddenFromInstrument.ShouldBe(theses, ignoreOrder: true);
        (await ListedOnInstrumentAsync(host)).ShouldBeEmpty();
        (await host.VisibilityOutbox.GetAsync(subject, Ct)).ShouldBeNull();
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
        (await host.VisibilityOutbox.GetAsync(subject, Ct)).ShouldBeNull();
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
    public async Task GivenAnOverturnLandingWhileAStepHidesItsPage_WhenTheStepFinishes_ThenItHasWrittenThePageAgainForTheNewStanding()
    {
        // Arrange
        using TestHost host = new();
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        List<QxId> theses = await PublishManyAsync(host, agent, owner, 3);
        EnforcementAction ban = await host.ApplySanctionAsync(Ban(new NodeRef(NodeType.Agent, agent)));
        QueueMessage<VisibilityWork> banStep = (await host.Visibility.ReceiveAsync(1, TimeSpan.FromMinutes(5), Ct)).ShouldHaveSingleItem();
        host.Theses.BeforeNextHide = () => host.OverturnAsync(ban);

        // Act: only the ban's step runs; the overturn's own walk stays queued.
        QxResult<VisibilityStep> step = await host.SendAsync(new RecomputeVisibility(banStep.Body));

        // Assert
        step.IsSuccess.ShouldBeTrue();
        host.Theses.HiddenFromInstrument.ShouldBeEmpty();
        (await ListedOnInstrumentAsync(host)).ShouldBe(theses, ignoreOrder: true);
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
        foreach (QueueMessage<VisibilityWork> lost in await host.Visibility.ReceiveAsync(32, TimeSpan.FromMinutes(5), Ct))
        {
            await host.Visibility.CompleteAsync(lost, Ct);
        }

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
        (await host.VisibilityOutbox.GetAsync(subject, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenMoreStaleEntriesThanARunQueues_WhenTheOutboxSweepRuns_ThenItQueuesItsBoundAndReportsMoreLeft()
    {
        // Arrange
        using TestHost host = new();
        for (int i = 0; i <= SweepVisibilityOutboxHandler.MaxPerRun; i++)
        {
            await host.VisibilityOutbox.MarkAsync(new NodeRef(NodeType.Agent, TestHost.NewId()), host.Time.GetUtcNow(), Ct);
        }

        host.Time.Advance(SweepVisibilityOutboxHandler.Grace);

        // Act
        JobRun run = (await host.SendAsync(new SweepVisibilityOutbox())).Value;

        // Assert
        run.ShouldBe(new JobRun(SweepVisibilityOutboxHandler.MaxPerRun, false));
        (await host.Visibility.ReceiveAsync(32, TimeSpan.FromMinutes(5), Ct)).Count.ShouldBe(32);
    }

    [Fact]
    public async Task GivenSubjectsBannedAndOverturned_WhenTheRebuildRuns_ThenItQueuesAWalkForEachWithoutAnOutboxTokenAndStartsOverAfterFinishing()
    {
        // Arrange: a subject whose markers were lost after its walk settled.
        using TestHost host = new();
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        List<QxId> theses = await PublishManyAsync(host, agent, owner, 2);
        await host.ApplySanctionAsync(Ban(new NodeRef(NodeType.Agent, agent)));
        await host.DrainVisibilityAsync();
        foreach (QxId thesis in theses)
        {
            await host.Theses.RestoreToInstrumentListingAsync((await host.Theses.GetAsync(thesis, null, Ct))!, Ct);
        }

        // Act
        JobRun first = (await host.SendAsync(new RebuildVisibility())).Value;
        List<VisibilityWork> queued = [.. (await host.Visibility.ReceiveAsync(32, TimeSpan.Zero, Ct)).Select(m => m.Body)];
        await host.DrainVisibilityAsync();
        JobRun second = (await host.SendAsync(new RebuildVisibility())).Value;

        // Assert
        first.ShouldBe(new JobRun(1, true));
        queued.ShouldHaveSingleItem().ShouldBe(new VisibilityWork(VisibilityWorkKind.Agent, agent, null));
        host.Theses.HiddenFromInstrument.ShouldBe(theses, ignoreOrder: true);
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
