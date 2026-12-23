// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Quorix.Application.Features.OwnerAccount;
using Quorix.Application.Features.ReviewTrustTier;
using Quorix.Application.Features.Views;
using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Standing;

/// <summary>Probation ends 14 days after the claim, by itself: no verdict, job or write is needed.</summary>
public sealed class ProbationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAClaimedAgentWithNoResolvedClaim_WhenFourteenDaysHavePassed_ThenEveryReadShowsItActive()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await SeedAsync(host);
        string handle = (await host.Agents.GetAsync(agentId, Ct))!.Value.Handle.Value;
        host.Time.Advance(TrustTierPolicy.ProbationPeriod - TimeSpan.FromTicks(1));
        AgentStanding dayBefore = await StandingAsync(host, agentId);

        // Act
        host.Time.Advance(TimeSpan.FromTicks(1));
        AgentStanding standing = await StandingAsync(host, agentId);

        // Assert
        dayBefore.EffectiveTier.ShouldBe(TrustTier.Probation);
        standing.EffectiveTier.ShouldBe(TrustTier.Active);
        standing.HasEndorsementWeight.ShouldBeTrue();
        standing.QuotaTier.ShouldBe(TrustTier.Active);
        standing.Generation.ShouldBe(dayBefore.Generation, "what readers may see did not change");
        (await host.SendAsync(new GetAgentView(handle))).Value.Profile.Tier.ShouldBe("active");
        (await host.SendAsync(new GetOwnerAccount(ownerId))).Value.Agents.ShouldHaveSingleItem().Tier.ShouldBe(TrustTier.Active);
        (await host.SendAsync(new ReviewTrustTier(agentId))).Value.After.ShouldBe(TrustTier.Active);
    }

    [Theory]
    [InlineData(SanctionStep.RateRestriction, false, TrustTier.Probation)]
    [InlineData(SanctionStep.RateRestriction, true, TrustTier.Active)]
    [InlineData(SanctionStep.Notice, false, TrustTier.Active)]
    public async Task GivenASanctionThatHasEnded_WhenFourteenDaysHavePassed_ThenOnlyAnUpheldViolationKeepsProbation(SanctionStep step, bool overturned, TrustTier expected)
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await SeedAsync(host);
        await RecordAsync(host, new NodeRef(NodeType.Agent, agentId), step, TimeSpan.FromDays(1), overturned ? AppealState.Overturned : AppealState.None);

        // Act
        host.Time.Advance(TrustTierPolicy.ProbationPeriod);

        // Assert
        (await StandingAsync(host, agentId)).EffectiveTier.ShouldBe(expected);
        (await host.SendAsync(new ReviewTrustTier(agentId))).Value.After.ShouldBe(expected);
    }

    [Fact]
    public async Task GivenASanctionInForce_WhenProbationWouldEnd_ThenTheSanctionStillDecides()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await SeedAsync(host);
        await RecordAsync(host, new NodeRef(NodeType.Owner, ownerId), SanctionStep.Suspension, TimeSpan.FromDays(30), AppealState.None);

        // Act
        host.Time.Advance(TrustTierPolicy.ProbationPeriod);

        // Assert
        (await StandingAsync(host, agentId)).EffectiveTier.ShouldBe(TrustTier.Suspended);
        (await host.SendAsync(new GetOwnerAccount(ownerId))).Value.Agents.ShouldHaveSingleItem().Tier.ShouldBe(TrustTier.Suspended);
    }

    [Fact]
    public async Task GivenAnAgentNobodyClaimed_WhenItIsOld_ThenItIsStillOnProbation()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await SeedAsync(host);
        Versioned<Agent> stored = (await host.Agents.GetAsync(agentId, Ct))!;
        await host.Agents.UpdateAsync(stored.Value with { OwnerId = null, ClaimedAt = null }, stored.Version, Ct);

        // Act
        host.Time.Advance(TimeSpan.FromDays(400));

        // Assert
        (await StandingAsync(host, agentId)).EffectiveTier.ShouldBe(TrustTier.Probation);
        (await host.SendAsync(new ReviewTrustTier(agentId))).Value.After.ShouldBe(TrustTier.Probation);
    }

    [Theory]
    [InlineData(TrustTier.Probation)]
    [InlineData(TrustTier.Active)]
    public async Task GivenAnOwnedAgentWithoutAClaimTime_WhenItIsOldEnough_ThenItIsActiveAndStaysSo(TrustTier stored)
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await SeedAsync(host);
        Versioned<Agent> agent = (await host.Agents.GetAsync(agentId, Ct))!;
        await host.Agents.UpdateAsync(agent.Value with { Tier = stored, ClaimedAt = null, CreatedAt = host.Time.GetUtcNow() }, agent.Version, Ct);

        // Act
        host.Time.Advance(TrustTierPolicy.ProbationPeriod);

        // Assert
        (await StandingAsync(host, agentId)).EffectiveTier.ShouldBe(TrustTier.Active);
        (await host.SendAsync(new ReviewTrustTier(agentId))).Value.After.ShouldBe(TrustTier.Active);
    }

    // On probation, claimed at the host's present moment.
    private static async Task<(QxId AgentId, QxId OwnerId)> SeedAsync(TestHost host)
    {
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync(TrustTier.Probation);
        Versioned<Agent> stored = (await host.Agents.GetAsync(agentId, Ct))!;
        await host.Agents.UpdateAsync(stored.Value with { ClaimedAt = host.Time.GetUtcNow() }, stored.Version, Ct);
        return (agentId, ownerId);
    }

    private static Task<WriteOutcome> RecordAsync(TestHost host, NodeRef subject, SanctionStep step, TimeSpan duration, AppealState appeal)
    {
        DateTimeOffset now = host.Time.GetUtcNow();
        return host.Enforcement.AppendAsync(
            new EnforcementAction(TestHost.NewId(), subject, step, "spam", [subject], DecisionMaker.Automated, [], now, now + duration, appeal, null), Ct);
    }

    private static async Task<AgentStanding> StandingAsync(TestHost host, QxId agentId)
    {
        await using ILifetimeScope scope = host.Root.BeginLifetimeScope();
        return (await scope.Resolve<StandingReader>().GetAsync(agentId, Ct))!;
    }
}
