// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Autofac;
using CsCheck;
using Quorix.Application.Enforcement;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Tests.Enforcement;

public sealed class SanctionPolicyTests
{
    private static readonly NodeRef Subject = new(NodeType.Agent, TestHost.NewId());

    [Fact]
    public void GivenAnyAutomatedDecision_WhenValidated_ThenItIsAcceptedOnlyIfItIsAtMostA72HourSuspension()
    {
        // INV-19: automation never bans and never suspends for longer than 72 hours.
        Gen<TimeSpan?> durations = Gen.Frequency((1, Gen.Const((TimeSpan?)null)), (9, Gen.Int[0, 24 * 40].Select(h => (TimeSpan?)TimeSpan.FromHours(h))));
        Gen.Select(Gen.Int[1, 7], durations).Sample(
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
        NodeRef thesis = new(NodeType.Thesis, TestHost.NewId());
        EnforcementAction quarantine = await host.ApplySanctionAsync(new SanctionDecision(thesis, SanctionStep.ContentQuarantine, "spam", [thesis], DecisionMaker.Automated, [], TimeSpan.FromDays(7)));
        await using ILifetimeScope scope = host.Root.BeginLifetimeScope();
        EnforcementService enforcement = scope.Resolve<EnforcementService>();

        // Act
        QxResult<EnforcementAction> appeal = await enforcement.RequestAppealAsync(thesis, quarantine.Id, TestContext.Current.CancellationToken);
        QxResult<EnforcementAction> decided = await enforcement.DecideAppealAsync(thesis, appeal.Value.Id, TestHost.NewId(), overturn: true, TestContext.Current.CancellationToken);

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
        Quorix.Application.Standing.AgentStanding? standing = await scope.Resolve<Quorix.Application.Standing.StandingReader>().GetAsync(agentId, TestContext.Current.CancellationToken);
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
            SanctionStep.ContentQuarantine => Content,
            _ => Subject,
        };
        return new(subject, step, "test_reason", [subject], by, reviewers, duration);
    }
}
