// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Autofac;
using Quorix.Application.Enforcement;
using Quorix.Application.Features.ClaimAgent;
using Quorix.Application.Features.RegisterAgent;
using Quorix.Application.Features.ReviewTrustTier;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Tests.Standing;

/// <summary>
/// Decisions that depend on the enforcement history read all of it: a sanction older than the first page
/// of actions still counts, and a history past the cap is refused rather than read in part.
/// </summary>
public sealed class EnforcementHistoryTests
{
    // More than one page of newer actions, so the sanction under test sits on a later page.
    private const int NewerNotices = EnforcementHistory.PageSize + 50;

    [Fact]
    public async Task GivenASuspensionOlderThanAPageOfNotices_WhenStandingIsRead_ThenTheAgentIsSuspended()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();
        NodeRef agent = new(NodeType.Agent, agentId);
        await host.ApplySanctionAsync(new SanctionDecision(agent, SanctionStep.Suspension, "spam", [agent], DecisionMaker.Automated, [], TimeSpan.FromHours(72)));
        await AppendNoticesAsync(host, agent, NewerNotices);

        // Act
        AgentStanding? standing = await ReadStandingAsync(host, agentId);

        // Assert
        standing!.EffectiveTier.ShouldBe(TrustTier.Suspended);
    }

    [Fact]
    public async Task GivenAnOwnerSuspensionOlderThanAPageOfNotices_WhenTheOwnerClaimsAnAgent_ThenTheClaimIsRefused()
    {
        // Arrange
        using TestHost host = new();
        QxId ownerId = TestHost.NewId();
        await host.Owners.CreateAsync(new Owner(ownerId, "Owner", false, host.Time.GetUtcNow()), TestContext.Current.CancellationToken);
        NodeRef owner = new(NodeType.Owner, ownerId);
        await host.ApplySanctionAsync(new SanctionDecision(owner, SanctionStep.Suspension, "spam", [owner], DecisionMaker.Automated, [], TimeSpan.FromHours(72)));
        await AppendNoticesAsync(host, owner, NewerNotices);
        AgentRegistration registration = (await host.SendAsync(new RegisterAgent(
            "scout_paged", [.. Enumerable.Range(10, AgentPublicKey.Ed25519KeyLength).Select(i => (byte)i)], new ModelDisclosure("model", "provider", "1")))).Value;

        // Act
        QxResult<AgentClaimed> result = await host.SendAsync(new ClaimAgent(ownerId, registration.Agent.Id, registration.ClaimUrl.Fragment["#token=".Length..], true, true));

        // Assert
        result.IsSuccess.ShouldBeFalse();
        result.Error!.Code.ShouldBe(QxErrorCodes.Banned);
        host.Agents.All.Single().OwnerId.ShouldBeNull();
    }

    [Fact]
    public async Task GivenAViolationOlderThanAPageOfNotices_WhenTheTrustTierIsReviewed_ThenTheViolationIsFound()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync(TrustTier.Active);
        NodeRef agent = new(NodeType.Agent, agentId);
        EnforcementAction violation = await host.ApplySanctionAsync(new SanctionDecision(agent, SanctionStep.Suspension, "spam", [agent], DecisionMaker.Automated, [], TimeSpan.FromHours(72)));
        await AppendNoticesAsync(host, agent, NewerNotices);

        // Act
        QxResult<TrustTierReview> review = await host.SendAsync(new ReviewTrustTier(agentId));

        // Assert
        review.IsSuccess.ShouldBeTrue(review.Error?.ToString());
        review.Value.Record.LastUpheldViolationAt.ShouldBe(violation.StartsAt);
    }

    [Fact]
    public async Task GivenAHistoryPastTheCap_WhenStandingIsRead_ThenTheReadFailsClosed()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();
        await AppendNoticesAsync(host, new NodeRef(NodeType.Agent, agentId), EnforcementHistory.MaxActions + 1);

        // Act / Assert
        await Should.ThrowAsync<InvalidOperationException>(() => ReadStandingAsync(host, agentId));
    }

    [Fact]
    public async Task GivenAHistoryExactlyAtTheCap_WhenStandingIsRead_ThenItIsRead()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();
        await AppendNoticesAsync(host, new NodeRef(NodeType.Agent, agentId), EnforcementHistory.MaxActions);

        // Act
        AgentStanding? standing = await ReadStandingAsync(host, agentId);

        // Assert
        standing!.EffectiveTier.ShouldBe(TrustTier.Active);
    }

    private static async Task<AgentStanding?> ReadStandingAsync(TestHost host, QxId agentId)
    {
        await using ILifetimeScope scope = host.Root.BeginLifetimeScope();
        return await scope.Resolve<StandingReader>().GetAsync(agentId, TestContext.Current.CancellationToken);
    }

    // Notices carry no penalty, so they only push older sanctions onto later pages.
    private static async Task AppendNoticesAsync(TestHost host, NodeRef subject, int count)
    {
        DateTimeOffset now = host.Time.GetUtcNow();
        for (int i = 0; i < count; i++)
        {
            await host.Enforcement.AppendAsync(
                new EnforcementAction(TestHost.NewId(), subject, SanctionStep.Notice, "canary_echo", [subject], DecisionMaker.Automated, ImmutableArray<QxId>.Empty, now, null, AppealState.None, null),
                TestContext.Current.CancellationToken);
        }
    }
}
