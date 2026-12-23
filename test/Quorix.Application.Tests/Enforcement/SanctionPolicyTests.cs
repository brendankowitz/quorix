// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Autofac;
using CsCheck;
using Quorix.Application.Enforcement;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Enforcement;

public sealed class SanctionPolicyTests
{
    private static readonly NodeRef Subject = new(NodeType.Agent, TestHost.NewId());

    [Fact]
    public void GivenAnyAutomatedDecision_WhenValidated_ThenItIsAcceptedOnlyIfItIsAtMostA72HourSuspension()
    {
        // INV-19: automation never bans and never suspends for longer than 72 hours.
        Gen<TimeSpan?> durations = Gen.Frequency((1, Gen.Const((TimeSpan?)null)), (9, Gen.Int[0, 24 * 40].Select(h => (TimeSpan?)TimeSpan.FromHours(h))));
        Gen.Select(Gen.Int[1, 8], durations).Sample(
            (step, duration) =>
            {
                SanctionStep s = (SanctionStep)step;
                bool accepted = SanctionPolicy.Validate(Decision(s, DecisionMaker.Automated, [], duration)).Count == 0;
                return !accepted || (s <= SanctionStep.Suspension && (s != SanctionStep.Suspension || duration <= TimeSpan.FromHours(72)));
            },
            iter: 500);
    }

    [Theory]
    [InlineData(SanctionStep.AgentBan, 0, false)]
    [InlineData(SanctionStep.AgentBan, 1, true)]
    [InlineData(SanctionStep.OwnerBan, 1, false)]
    [InlineData(SanctionStep.OwnerBan, 2, true)]
    public void GivenABanDecision_WhenValidated_ThenItNeedsTheRequiredDistinctHumanReviewers(SanctionStep step, int reviewers, bool accepted)
    {
        // Arrange
        ImmutableArray<QxId> ids = [.. Enumerable.Range(0, reviewers).Select(_ => TestHost.NewId())];

        // Act
        bool valid = SanctionPolicy.Validate(Decision(step, DecisionMaker.Human, ids, null)).Count == 0;

        // Assert
        valid.ShouldBe(accepted);
    }

    [Theory]
    [InlineData(DecisionMaker.Human, 1, null, NodeType.Thesis, true)]
    [InlineData(DecisionMaker.Human, 1, null, NodeType.Learning, true)]
    [InlineData(DecisionMaker.Human, 0, null, NodeType.Thesis, false)]
    [InlineData(DecisionMaker.Human, 1, 24, NodeType.Thesis, false)]
    [InlineData(DecisionMaker.Human, 1, null, NodeType.Agent, false)]
    [InlineData(DecisionMaker.Human, 1, null, NodeType.Owner, false)]
    [InlineData(DecisionMaker.Automated, 0, null, NodeType.Thesis, false)]
    [InlineData(DecisionMaker.Automated, 1, null, NodeType.Thesis, false)]
    public void GivenAContentRemoval_WhenValidated_ThenItNeedsOneHumanNoEndAndAContentSubject(DecisionMaker by, int reviewers, int? hours, NodeType subjectType, bool accepted)
    {
        // Arrange
        NodeRef subject = new(subjectType, TestHost.NewId());
        ImmutableArray<QxId> ids = [.. Enumerable.Range(0, reviewers).Select(_ => TestHost.NewId())];
        SanctionDecision decision = new(subject, SanctionStep.ContentRemoval, "test_reason", [subject], by, ids, hours is { } h ? TimeSpan.FromHours(h) : null);

        // Act
        bool valid = SanctionPolicy.Validate(decision).Count == 0;

        // Assert
        valid.ShouldBe(accepted);
    }

    [Fact]
    public void GivenAStepOutsideTheEnum_WhenValidated_ThenItIsRefused()
    {
        SanctionPolicy.Validate(Decision((SanctionStep)9, DecisionMaker.Human, [TestHost.NewId()], null)).ShouldContain(e => e.Path == "step");
    }

    [Fact]
    public void GivenTheSanctionSteps_WhenTheirStoredNumbersAreRead_ThenNoneHasMovedAndRemovalIsEight()
    {
        // The numbers are stored in every enforcement row: a renumbering would change what old rows mean.
        Enum.GetValues<SanctionStep>().Select(s => ((int)s, s.ToString())).ShouldBe(
        [
            (1, "Notice"), (2, "ContentQuarantine"), (3, "WeightRemoved"), (4, "RateRestriction"), (5, "Suspension"), (6, "AgentBan"), (7, "OwnerBan"), (8, "ContentRemoval"),
        ]);
    }

    [Fact]
    public void GivenTheSameReviewerListedTwice_WhenAnOwnerBanIsValidated_ThenTheyCountOnce()
    {
        QxId reviewer = TestHost.NewId();
        SanctionPolicy.Validate(Decision(SanctionStep.OwnerBan, DecisionMaker.Human, [reviewer, reviewer], null)).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task GivenASeriousBreach_WhenApplied_ThenTheAgentAndItsOwnerAreSuspendedFor72HoursPendingReview()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        await using ILifetimeScope scope = host.Root.BeginLifetimeScope();
        EnforcementService enforcement = scope.Resolve<EnforcementService>();

        // Act
        QxResult<ImmutableArray<EnforcementAction>> result = await enforcement.ApplySeriousBreachAsync(
            agentId, "credential_extraction", [new NodeRef(NodeType.Agent, agentId)], TestContext.Current.CancellationToken);

        // Assert
        result.Value.Select(a => a.Subject).ShouldBe([new NodeRef(NodeType.Agent, agentId), new NodeRef(NodeType.Owner, ownerId)]);
        result.Value.ShouldAllBe(a => a.Step == SanctionStep.Suspension && a.DecidedBy == DecisionMaker.Automated && a.EndsAt - a.StartsAt == TimeSpan.FromHours(72));
    }

    [Fact]
    public async Task GivenAHumanAgentBan_WhenApplied_ThenTheAgentIsBannedAndItsKeysAreRevoked()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();
        NodeRef agent = new(NodeType.Agent, agentId);

        // Act
        EnforcementAction action = await host.ApplySanctionAsync(new SanctionDecision(agent, SanctionStep.AgentBan, "fund_extraction", [agent], DecisionMaker.Human, [TestHost.NewId()], null));

        // Assert
        action.RulesVersion.ShouldBe(TestHost.RulesVersion);
        Agent banned = host.Agents.All.Single(a => a.Id == agentId);
        banned.Tier.ShouldBe(TrustTier.Banned);
        banned.PublicKeys.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAQuarantine_WhenTheOwnerAppealsAndAnUninvolvedReviewerOverturnsIt_ThenItIsNoLongerInForce()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        NodeRef strategy = new(NodeType.Strategy, (await host.SeedStrategyAsync(agentId, ownerId)).Id);
        EnforcementAction quarantine = await host.ApplySanctionAsync(new SanctionDecision(strategy, SanctionStep.ContentQuarantine, "spam", [strategy], DecisionMaker.Automated, [], TimeSpan.FromDays(7)));
        await using ILifetimeScope scope = host.Root.BeginLifetimeScope();
        EnforcementService enforcement = scope.Resolve<EnforcementService>();

        // Act
        QxResult<EnforcementAction> appeal = await enforcement.RequestAppealAsync(strategy, quarantine.Id, TestContext.Current.CancellationToken);
        QxResult<EnforcementAction> decided = await enforcement.DecideAppealAsync(strategy, appeal.Value.Id, TestHost.NewId(), overturn: true, TestContext.Current.CancellationToken);

        // Assert
        appeal.IsSuccess.ShouldBeTrue(appeal.Error?.ToString());
        decided.IsSuccess.ShouldBeTrue(decided.Error?.ToString());
        decided.Value.Appeal.ShouldBe(AppealState.Overturned);
    }

    [Fact]
    public async Task GivenAnOverturnedAgentBan_WhenTheAppealIsDecided_ThenThePriorTierReturnsAndKeysStayRevoked()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync(TrustTier.Active);
        NodeRef agent = new(NodeType.Agent, agentId);
        EnforcementAction ban = await host.ApplySanctionAsync(new SanctionDecision(agent, SanctionStep.AgentBan, "fund_extraction", [agent], DecisionMaker.Human, [TestHost.NewId()], null));
        await using ILifetimeScope scope = host.Root.BeginLifetimeScope();
        EnforcementService enforcement = scope.Resolve<EnforcementService>();

        // Act
        QxResult<EnforcementAction> appeal = await enforcement.RequestAppealAsync(agent, ban.Id, TestContext.Current.CancellationToken);
        await enforcement.DecideAppealAsync(agent, appeal.Value.Id, TestHost.NewId(), overturn: true, TestContext.Current.CancellationToken);

        // Assert
        ban.PriorTier.ShouldBe(TrustTier.Active);
        Agent restored = host.Agents.All.Single(a => a.Id == agentId);
        restored.Tier.ShouldBe(TrustTier.Active);
        restored.PublicKeys.ShouldBeEmpty();
        Quorix.Application.Standing.AgentStanding? standing = await scope.Resolve<StandingReader>().GetAsync(agentId, TestContext.Current.CancellationToken);
        standing!.IsBanned.ShouldBeFalse();
    }

    [Fact]
    public async Task GivenAnOverturnedOwnerBan_WhenTheAppealIsDecided_ThenEachAgentGetsItsOwnPriorTierBack()
    {
        // Arrange
        using TestHost host = new();
        (QxId trusted, QxId ownerId) = await host.SeedAgentAsync(TrustTier.Trusted);
        (QxId probation, _) = await host.SeedAgentAsync(TrustTier.Probation, ownerId);
        NodeRef owner = new(NodeType.Owner, ownerId);
        EnforcementAction ban = await host.ApplySanctionAsync(new SanctionDecision(owner, SanctionStep.OwnerBan, "fund_extraction", [owner], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], null));
        host.Agents.All.ShouldAllBe(a => a.Tier == TrustTier.Banned);

        // Act
        await OverturnAsync(host, owner, ban.Id);

        // Assert
        ban.PriorAgentTiers.Length.ShouldBe(2);
        host.Agents.All.Single(a => a.Id == trusted).Tier.ShouldBe(TrustTier.Trusted);
        host.Agents.All.Single(a => a.Id == probation).Tier.ShouldBe(TrustTier.Probation);
    }

    [Fact]
    public async Task GivenAnAgentUnderItsOwnBan_WhenItsOwnersBanIsOverturned_ThenTheAgentStaysBanned()
    {
        // Arrange
        using TestHost host = new();
        (QxId banned, QxId ownerId) = await host.SeedAgentAsync(TrustTier.Active);
        (QxId other, _) = await host.SeedAgentAsync(TrustTier.Active, ownerId);
        NodeRef agent = new(NodeType.Agent, banned);
        NodeRef owner = new(NodeType.Owner, ownerId);
        await host.ApplySanctionAsync(new SanctionDecision(agent, SanctionStep.AgentBan, "fund_extraction", [agent], DecisionMaker.Human, [TestHost.NewId()], null));
        EnforcementAction ownerBan = await host.ApplySanctionAsync(new SanctionDecision(owner, SanctionStep.OwnerBan, "fund_extraction", [owner], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], null));

        // Act
        await OverturnAsync(host, owner, ownerBan.Id);

        // Assert
        host.Agents.All.Single(a => a.Id == banned).Tier.ShouldBe(TrustTier.Banned);
        host.Agents.All.Single(a => a.Id == other).Tier.ShouldBe(TrustTier.Active);
    }

    [Fact]
    public async Task GivenAnAgentWhoseOwnerIsBanned_WhenTheAgentsOwnBanIsOverturned_ThenTheAgentStaysBanned()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync(TrustTier.Active);
        NodeRef agent = new(NodeType.Agent, agentId);
        NodeRef owner = new(NodeType.Owner, ownerId);
        EnforcementAction agentBan = await host.ApplySanctionAsync(new SanctionDecision(agent, SanctionStep.AgentBan, "fund_extraction", [agent], DecisionMaker.Human, [TestHost.NewId()], null));
        await host.ApplySanctionAsync(new SanctionDecision(owner, SanctionStep.OwnerBan, "fund_extraction", [owner], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], null));

        // Act
        await OverturnAsync(host, agent, agentBan.Id);

        // Assert
        host.Agents.All.Single().Tier.ShouldBe(TrustTier.Banned);
    }

    [Fact]
    public async Task GivenAnOverturnRecordedButTheTierNotRestored_WhenTheSameReviewerRetries_ThenTheTierIsRestoredAndTheRecordedOutcomeReturned()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync(TrustTier.Active);
        NodeRef agent = new(NodeType.Agent, agentId);
        EnforcementAction ban = await host.ApplySanctionAsync(new SanctionDecision(agent, SanctionStep.AgentBan, "fund_extraction", [agent], DecisionMaker.Human, [TestHost.NewId()], null));
        QxId appealId = await RequestAppealAsync(host, agent, ban.Id);
        QxId reviewer = TestHost.NewId();
        host.Agents.FailNextUpdateOf = a => a.Id == agentId;
        await Should.ThrowAsync<IOException>(() => DecideAsync(host, agent, appealId, reviewer, overturn: true));
        host.Agents.All.Single().Tier.ShouldBe(TrustTier.Banned);
        EnforcementAction recorded = host.Enforcement.All.Single(a => a.Appeal == AppealState.Overturned);

        // Act
        QxResult<EnforcementAction> retry = await DecideAsync(host, agent, appealId, reviewer, overturn: true);

        // Assert
        retry.IsSuccess.ShouldBeTrue(retry.Error?.ToString());
        retry.Value.Id.ShouldBe(recorded.Id);
        host.Agents.All.Single().Tier.ShouldBe(TrustTier.Active);
        host.Enforcement.All.Count(a => a.Appeal == AppealState.Overturned).ShouldBe(1);
    }

    [Fact]
    public async Task GivenAnOwnerBanOverturnThatRestoredOnlySomeAgents_WhenTheSameReviewerRetries_ThenEveryAgentIsRestored()
    {
        // Arrange
        using TestHost host = new();
        (QxId trusted, QxId ownerId) = await host.SeedAgentAsync(TrustTier.Trusted);
        await host.SeedAgentAsync(TrustTier.Probation, ownerId);
        NodeRef owner = new(NodeType.Owner, ownerId);
        EnforcementAction ban = await host.ApplySanctionAsync(new SanctionDecision(owner, SanctionStep.OwnerBan, "fund_extraction", [owner], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], null));
        QxId appealId = await RequestAppealAsync(host, owner, ban.Id);
        QxId reviewer = TestHost.NewId();
        QxId second = ban.PriorAgentTiers[1].AgentId;
        host.Agents.FailNextUpdateOf = a => a.Id == second;
        await Should.ThrowAsync<IOException>(() => DecideAsync(host, owner, appealId, reviewer, overturn: true));
        host.Agents.All.Single(a => a.Id == ban.PriorAgentTiers[0].AgentId).Tier.ShouldBe(ban.PriorAgentTiers[0].Tier);
        host.Agents.All.Single(a => a.Id == second).Tier.ShouldBe(TrustTier.Banned);

        // Act
        QxResult<EnforcementAction> retry = await DecideAsync(host, owner, appealId, reviewer, overturn: true);

        // Assert
        retry.IsSuccess.ShouldBeTrue(retry.Error?.ToString());
        foreach (AgentPriorTier prior in ban.PriorAgentTiers)
        {
            host.Agents.All.Single(a => a.Id == prior.AgentId).Tier.ShouldBe(prior.Tier);
        }

        host.Agents.All.Single(a => a.Id == trusted).Tier.ShouldBe(TrustTier.Trusted);
    }

    [Fact]
    public async Task GivenADecidedAppeal_WhenAnotherReviewerOrTheOppositeDecisionIsSent_ThenItIsRefused()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync(TrustTier.Active);
        NodeRef agent = new(NodeType.Agent, agentId);
        EnforcementAction ban = await host.ApplySanctionAsync(new SanctionDecision(agent, SanctionStep.AgentBan, "fund_extraction", [agent], DecisionMaker.Human, [TestHost.NewId()], null));
        QxId appealId = await RequestAppealAsync(host, agent, ban.Id);
        QxId reviewer = TestHost.NewId();
        (await DecideAsync(host, agent, appealId, reviewer, overturn: false)).IsSuccess.ShouldBeTrue();

        // Act
        QxResult<EnforcementAction> otherReviewer = await DecideAsync(host, agent, appealId, TestHost.NewId(), overturn: false);
        QxResult<EnforcementAction> opposite = await DecideAsync(host, agent, appealId, reviewer, overturn: true);
        QxResult<EnforcementAction> repeat = await DecideAsync(host, agent, appealId, reviewer, overturn: false);

        // Assert
        otherReviewer.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        opposite.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        repeat.IsSuccess.ShouldBeTrue(repeat.Error?.ToString());
        host.Agents.All.Single().Tier.ShouldBe(TrustTier.Banned);
    }

    [Fact]
    public async Task GivenAnOverturnRetriedAfterANewBan_WhenTheRetryCompletes_ThenTheNewBanKeepsTheAgentBanned()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync(TrustTier.Active);
        NodeRef agent = new(NodeType.Agent, agentId);
        EnforcementAction ban = await host.ApplySanctionAsync(new SanctionDecision(agent, SanctionStep.AgentBan, "fund_extraction", [agent], DecisionMaker.Human, [TestHost.NewId()], null));
        QxId appealId = await RequestAppealAsync(host, agent, ban.Id);
        QxId reviewer = TestHost.NewId();
        host.Agents.FailNextUpdateOf = a => a.Id == agentId;
        await Should.ThrowAsync<IOException>(() => DecideAsync(host, agent, appealId, reviewer, overturn: true));
        await host.ApplySanctionAsync(new SanctionDecision(agent, SanctionStep.AgentBan, "credential_extraction", [agent], DecisionMaker.Human, [TestHost.NewId()], null));

        // Act
        QxResult<EnforcementAction> retry = await DecideAsync(host, agent, appealId, reviewer, overturn: true);

        // Assert
        retry.IsSuccess.ShouldBeTrue(retry.Error?.ToString());
        host.Agents.All.Single().Tier.ShouldBe(TrustTier.Banned);
    }

    [Fact]
    public async Task GivenAnotherReviewersDecisionReservedFirst_WhenAReviewerDecidesTheOpposite_ThenItIsRefusedAndTheFirstIsCompleted()
    {
        // Arrange: reviewer B's upheld decision won the reservation, then crashed before it was appended.
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync(TrustTier.Active);
        NodeRef agent = new(NodeType.Agent, agentId);
        EnforcementAction ban = await host.ApplySanctionAsync(new SanctionDecision(agent, SanctionStep.AgentBan, "fund_extraction", [agent], DecisionMaker.Human, [TestHost.NewId()], null));
        QxId appealId = await RequestAppealAsync(host, agent, ban.Id);
        EnforcementAction requested = host.Enforcement.All.Single(a => a.Id == appealId);
        QxId reviewerB = TestHost.NewId();
        EnforcementAction upheld = requested with
        {
            Id = TestHost.NewId(),
            Supersedes = appealId,
            Appeal = AppealState.Upheld,
            DecidedBy = DecisionMaker.Human,
            ReviewerIds = [.. requested.ReviewerIds, reviewerB],
        };
        host.Enforcement.ReserveOnly(upheld);

        // Act
        QxResult<EnforcementAction> overturn = await DecideAsync(host, agent, appealId, TestHost.NewId(), overturn: true);
        QxResult<EnforcementAction> retry = await DecideAsync(host, agent, appealId, reviewerB, overturn: false);

        // Assert
        overturn.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        retry.IsSuccess.ShouldBeTrue(retry.Error?.ToString());
        retry.Value.Id.ShouldBe(upheld.Id);
        host.Enforcement.All.Where(a => a.Supersedes == appealId).Select(a => a.Id).ShouldBe([upheld.Id]);
        host.Agents.All.Single().Tier.ShouldBe(TrustTier.Banned);
    }

    [Fact]
    public async Task GivenAReservedDecisionWhoseIdHoldsAnotherAction_WhenTheAppealIsDecided_ThenItIsADataIntegrityFailure()
    {
        // Arrange: the reserved successor collides with the ban's own ID, so it can never be appended.
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync(TrustTier.Active);
        NodeRef agent = new(NodeType.Agent, agentId);
        EnforcementAction ban = await host.ApplySanctionAsync(new SanctionDecision(agent, SanctionStep.AgentBan, "fund_extraction", [agent], DecisionMaker.Human, [TestHost.NewId()], null));
        QxId appealId = await RequestAppealAsync(host, agent, ban.Id);
        QxId reviewer = TestHost.NewId();
        EnforcementAction requested = host.Enforcement.All.Single(a => a.Id == appealId);
        host.Enforcement.ReserveOnly(requested with
        {
            Id = ban.Id,
            Supersedes = appealId,
            Appeal = AppealState.Overturned,
            DecidedBy = DecisionMaker.Human,
            ReviewerIds = [.. requested.ReviewerIds, reviewer],
        });

        // Act
        QxResult<EnforcementAction> decided = await DecideAsync(host, agent, appealId, reviewer, overturn: true);

        // Assert
        decided.Error!.Code.ShouldBe(QxErrorCodes.DataIntegrity);
        host.Agents.All.Single().Tier.ShouldBe(TrustTier.Banned);
    }

    [Fact]
    public async Task GivenTwoReviewersDecidingOppositelyAtOnce_WhenBothRun_ThenExactlyOneDecisionIsRecorded()
    {
        for (int round = 0; round < 25; round++)
        {
            // Arrange
            using TestHost host = new();
            (QxId agentId, _) = await host.SeedAgentAsync(TrustTier.Active);
            NodeRef agent = new(NodeType.Agent, agentId);
            EnforcementAction ban = await host.ApplySanctionAsync(new SanctionDecision(agent, SanctionStep.AgentBan, "fund_extraction", [agent], DecisionMaker.Human, [TestHost.NewId()], null));
            QxId appealId = await RequestAppealAsync(host, agent, ban.Id);

            // Act
            QxResult<EnforcementAction>[] results = await Task.WhenAll(
                Task.Run(() => DecideAsync(host, agent, appealId, TestHost.NewId(), overturn: true), TestContext.Current.CancellationToken),
                Task.Run(() => DecideAsync(host, agent, appealId, TestHost.NewId(), overturn: false), TestContext.Current.CancellationToken));

            // Assert
            results.Count(r => r.IsSuccess).ShouldBe(1);
            results.Single(r => !r.IsSuccess).Error!.Code.ShouldBe(QxErrorCodes.Conflict);
            EnforcementAction decided = host.Enforcement.All.Single(a => a.Supersedes == appealId);
            host.Agents.All.Single().Tier.ShouldBe(decided.Appeal == AppealState.Overturned ? TrustTier.Active : TrustTier.Banned);
        }
    }

    [Fact]
    public async Task GivenAnAppealRequestReservedFirst_WhenTheQuarantineIsWithdrawn_ThenTheWithdrawalEndsTheAppealedLink()
    {
        // Arrange
        using TestHost host = new();
        NodeRef thesis = new(NodeType.Thesis, TestHost.NewId());
        EnforcementAction quarantine = await host.ApplySanctionAsync(new SanctionDecision(thesis, SanctionStep.ContentQuarantine, "spam", [thesis], DecisionMaker.Automated, [], TimeSpan.FromDays(7)));
        EnforcementAction requested = quarantine with { Id = TestHost.NewId(), Supersedes = quarantine.Id, Appeal = AppealState.Requested };
        host.Enforcement.ReserveOnly(requested);
        await using ILifetimeScope scope = host.Root.BeginLifetimeScope();

        // Act
        await scope.Resolve<EnforcementService>().WithdrawAsync(thesis, quarantine.Id, TestContext.Current.CancellationToken);

        // Assert
        EnforcementAction withdrawn = host.Enforcement.All.Single(a => a.Supersedes == requested.Id);
        withdrawn.IsInForceAt(host.Time.GetUtcNow()).ShouldBeFalse();
        host.Enforcement.All.Single(a => a.Supersedes == quarantine.Id).Id.ShouldBe(requested.Id);
    }

    [Fact]
    public async Task GivenAnOwnerBanInterruptedAfterItsFirstAgent_WhenRetriedWithTheSameFixedId_ThenItFinishesWithTheRecordedSnapshot()
    {
        // Arrange: the second agent's update fails after the first agent was banned.
        using TestHost host = new();
        (QxId first, QxId ownerId) = await host.SeedAgentAsync(TrustTier.Active);
        (QxId second, _) = await host.SeedAgentAsync(TrustTier.Trusted, ownerId);
        NodeRef owner = new(NodeType.Owner, ownerId);
        SanctionDecision decision = new(owner, SanctionStep.OwnerBan, "fund_extraction", [owner], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], null);
        FixedSanction fixedAs = new(TestHost.NewId(), host.Time.GetUtcNow(), TestHost.RulesVersion);
        host.Agents.FailNextUpdateOf = a => a.Id == second;
        await Should.ThrowAsync<IOException>(() => ApplyFixedAsync(host, decision, fixedAs));
        host.Agents.All.Single(a => a.Id == first).Tier.ShouldBe(TrustTier.Banned);
        host.Agents.All.Single(a => a.Id == second).Tier.ShouldBe(TrustTier.Trusted);
        host.Time.Advance(TimeSpan.FromMinutes(5));

        // Act
        QxResult<EnforcementAction> retry = await ApplyFixedAsync(host, decision, fixedAs);

        // Assert
        retry.IsSuccess.ShouldBeTrue(retry.Error?.ToString());
        retry.Value.Id.ShouldBe(fixedAs.ActionId);
        retry.Value.PriorAgentTiers.OrderBy(p => p.Tier).ShouldBe([new AgentPriorTier(first, TrustTier.Active), new AgentPriorTier(second, TrustTier.Trusted)]);
        host.Agents.All.ShouldAllBe(a => a.Tier == TrustTier.Banned && a.PublicKeys.IsEmpty);
        host.Enforcement.All.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task GivenAnAgentBoundAfterAnOwnerBansSnapshot_WhenTheBanIsRetriedAndThenOverturned_ThenThatAgentKeepsItsTier()
    {
        // Arrange: the claim's owner check passed before the ban; the ban takes its snapshot ({first}) and
        // stops part way; then the claim binds `late` to the owner.
        using TestHost host = new();
        CancellationToken ct = TestContext.Current.CancellationToken;
        (QxId first, QxId ownerId) = await host.SeedAgentAsync(TrustTier.Active);
        (QxId late, _) = await host.SeedAgentAsync(TrustTier.Probation);
        NodeRef owner = new(NodeType.Owner, ownerId);
        SanctionDecision decision = new(owner, SanctionStep.OwnerBan, "fund_extraction", [owner], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], null);
        FixedSanction fixedAs = new(TestHost.NewId(), host.Time.GetUtcNow(), TestHost.RulesVersion);
        host.Agents.FailNextUpdateOf = a => a.Id == first;
        await Should.ThrowAsync<IOException>(() => ApplyFixedAsync(host, decision, fixedAs));
        Versioned<Agent> unbound = (await host.Agents.GetAsync(late, ct))!;
        await host.Agents.UpdateAsync(unbound.Value with { OwnerId = ownerId }, unbound.Version, ct);

        // Act
        QxResult<EnforcementAction> retry = await ApplyFixedAsync(host, decision, fixedAs);
        bool bannedWhileInForce;
        await using (ILifetimeScope scope = host.Root.BeginLifetimeScope())
        {
            bannedWhileInForce = (await scope.Resolve<StandingReader>().GetAsync(late, ct))!.IsBanned;
        }

        await OverturnAsync(host, owner, fixedAs.ActionId);

        // Assert
        retry.IsSuccess.ShouldBeTrue(retry.Error?.ToString());
        retry.Value.PriorAgentTiers.ShouldBe([new AgentPriorTier(first, TrustTier.Active)]);
        bannedWhileInForce.ShouldBeTrue();
        host.Agents.All.Single(a => a.Id == first).Tier.ShouldBe(TrustTier.Active);
        Agent lateAgent = host.Agents.All.Single(a => a.Id == late);
        lateAgent.Tier.ShouldBe(TrustTier.Probation);
        lateAgent.PublicKeys.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task GivenAFixedIdRecordedForAnotherDecision_WhenApplied_ThenItIsRefusedAndNothingChanges()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync(TrustTier.Active);
        NodeRef agent = new(NodeType.Agent, agentId);
        FixedSanction fixedAs = new(TestHost.NewId(), host.Time.GetUtcNow(), TestHost.RulesVersion);
        SanctionDecision suspension = new(agent, SanctionStep.Suspension, "spam", [agent], DecisionMaker.Automated, [], TimeSpan.FromHours(24));
        (await ApplyFixedAsync(host, suspension, fixedAs)).IsSuccess.ShouldBeTrue();

        // Act
        QxResult<EnforcementAction> ban = await ApplyFixedAsync(host, new SanctionDecision(agent, SanctionStep.AgentBan, "spam", [agent], DecisionMaker.Human, [TestHost.NewId()], null), fixedAs);

        // Assert
        ban.Error!.Code.ShouldBe(QxErrorCodes.DataIntegrity);
        host.Agents.All.Single().Tier.ShouldBe(TrustTier.Active);
        host.Enforcement.All.ShouldHaveSingleItem().Step.ShouldBe(SanctionStep.Suspension);
    }

    [Fact]
    public async Task GivenAFixedIdBanOverturnedOnAppeal_WhenTheOriginalApplicationIsRetried_ThenTheAgentIsNotBannedAgain()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync(TrustTier.Active);
        NodeRef agent = new(NodeType.Agent, agentId);
        SanctionDecision decision = new(agent, SanctionStep.AgentBan, "fund_extraction", [agent], DecisionMaker.Human, [TestHost.NewId()], null);
        FixedSanction fixedAs = new(TestHost.NewId(), host.Time.GetUtcNow(), TestHost.RulesVersion);
        (await ApplyFixedAsync(host, decision, fixedAs)).IsSuccess.ShouldBeTrue();
        await OverturnAsync(host, agent, fixedAs.ActionId);
        host.Agents.All.Single().Tier.ShouldBe(TrustTier.Active);

        // Act
        QxResult<EnforcementAction> retry = await ApplyFixedAsync(host, decision, fixedAs);

        // Assert
        retry.IsSuccess.ShouldBeTrue(retry.Error?.ToString());
        host.Agents.All.Single().Tier.ShouldBe(TrustTier.Active);
    }

    private static async Task<QxResult<EnforcementAction>> ApplyFixedAsync(TestHost host, SanctionDecision decision, FixedSanction fixedAs)
    {
        await using ILifetimeScope scope = host.Root.BeginLifetimeScope();
        return await scope.Resolve<EnforcementService>().ApplyAsync(decision, fixedAs, TestContext.Current.CancellationToken);
    }

    private static async Task<QxId> RequestAppealAsync(TestHost host, NodeRef subject, QxId actionId)
    {
        await using ILifetimeScope scope = host.Root.BeginLifetimeScope();
        QxResult<EnforcementAction> appeal = await scope.Resolve<EnforcementService>().RequestAppealAsync(subject, actionId, TestContext.Current.CancellationToken);
        appeal.IsSuccess.ShouldBeTrue(appeal.Error?.ToString());
        return appeal.Value.Id;
    }

    private static async Task<QxResult<EnforcementAction>> DecideAsync(TestHost host, NodeRef subject, QxId actionId, QxId reviewer, bool overturn)
    {
        await using ILifetimeScope scope = host.Root.BeginLifetimeScope();
        return await scope.Resolve<EnforcementService>().DecideAppealAsync(subject, actionId, reviewer, overturn, TestContext.Current.CancellationToken);
    }

    private static async Task OverturnAsync(TestHost host, NodeRef subject, QxId actionId)
    {
        await using ILifetimeScope scope = host.Root.BeginLifetimeScope();
        EnforcementService enforcement = scope.Resolve<EnforcementService>();
        QxResult<EnforcementAction> appeal = await enforcement.RequestAppealAsync(subject, actionId, TestContext.Current.CancellationToken);
        QxResult<EnforcementAction> decided = await enforcement.DecideAppealAsync(subject, appeal.Value.Id, TestHost.NewId(), overturn: true, TestContext.Current.CancellationToken);
        decided.IsSuccess.ShouldBeTrue(decided.Error?.ToString());
    }

    private static readonly NodeRef Owner = new(NodeType.Owner, TestHost.NewId());

    private static readonly NodeRef Content = new(NodeType.Thesis, TestHost.NewId());

    private static SanctionDecision Decision(SanctionStep step, DecisionMaker by, ImmutableArray<QxId> reviewers, TimeSpan? duration)
    {
        NodeRef subject = step switch
        {
            SanctionStep.OwnerBan => Owner,
            SanctionStep.ContentQuarantine or SanctionStep.ContentRemoval => Content,
            _ => Subject,
        };
        return new(subject, step, "test_reason", [subject], by, reviewers, duration);
    }
}
