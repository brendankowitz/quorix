// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Autofac;
using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Standing;

/// <summary>The standing generation that orders visibility decisions only grows, owner changes included.</summary>
public sealed class StandingGenerationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAnAgentWhoseOwnerHasALongHistory_WhenItIsMovedToAnOwnerWithNone_ThenItsGenerationStillGrows()
    {
        // Arrange: the first owner carries enforcement actions the second owner does not.
        using TestHost host = new();
        (QxId agentId, QxId first) = await host.SeedAgentAsync();
        NodeRef firstOwner = new(NodeType.Owner, first);
        for (int i = 0; i < 3; i++)
        {
            await host.Enforcement.AppendAsync(
                new EnforcementAction(TestHost.NewId(), firstOwner, SanctionStep.Notice, "canary_echo", [firstOwner], DecisionMaker.Automated, ImmutableArray<QxId>.Empty, host.Time.GetUtcNow(), null, AppealState.None, null),
                Ct);
        }

        long before = (await ReadStandingAsync(host, agentId))!.Generation;
        Versioned<Agent> stored = (await host.Agents.GetAsync(agentId, Ct))!;

        // Act
        await host.Agents.UpdateAsync(stored.Value.WithOwner(TestHost.NewId(), host.Time.GetUtcNow()), stored.Version, Ct);
        long after = (await ReadStandingAsync(host, agentId))!.Generation;

        // Assert
        after.ShouldBeGreaterThan(before);
    }

    [Theory]
    [InlineData(NodeType.Agent, 1, 1)]
    [InlineData(NodeType.Owner, 1, 1)]
    [InlineData(NodeType.Agent, 0, 2)]
    public async Task GivenABanRecordedWhileTheStandingIsRead_WhenItIsCountedInTheGeneration_ThenTheAgentReadsAsBanned(NodeType type, int laterBy, int aheadBy)
    {
        // Arrange: the clock moves on during the read, or the machine that records the ban has a clock ahead of this one.
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        NodeRef subject = new(type, type == NodeType.Agent ? agentId : ownerId);
        long before = (await ReadStandingAsync(host, agentId))!.Generation;
        DateTimeOffset bannedAt = host.Time.GetUtcNow().AddSeconds(aheadBy);
        host.Enforcement.BeforeNextListOf = (subject, async () =>
        {
            host.Time.Advance(TimeSpan.FromSeconds(laterBy));
            await host.Enforcement.AppendAsync(
                new EnforcementAction(TestHost.NewId(), subject, type == NodeType.Agent ? SanctionStep.AgentBan : SanctionStep.OwnerBan, "spam", [subject], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], bannedAt, null, AppealState.None, null),
                Ct);
        });

        // Act
        AgentStanding standing = (await ReadStandingAsync(host, agentId))!;

        // Assert
        standing.Generation.ShouldBeGreaterThan(before);
        standing.IsBanned.ShouldBeTrue();
    }

    [Fact]
    public void GivenAnAgent_WhenAnOwnerIsSet_ThenTheOwnerChangeIsCounted()
    {
        // Arrange
        Agent agent = new(TestHost.NewId(), Handle.Parse("agent_one"), null, new ModelDisclosure("model", "provider", "1"), [], TrustTier.Probation, DateTimeOffset.UnixEpoch);
        DateTimeOffset at = DateTimeOffset.UnixEpoch.AddHours(1);

        // Act
        Agent claimed = agent.WithOwner(TestHost.NewId(), at);

        // Assert
        claimed.OwnerChanges.ShouldBe(1);
        claimed.ClaimedAt.ShouldBe(at);
        claimed.WithOwner(TestHost.NewId(), at).OwnerChanges.ShouldBe(2);
    }

    private static async Task<AgentStanding?> ReadStandingAsync(TestHost host, QxId agentId)
    {
        await using ILifetimeScope scope = host.Root.BeginLifetimeScope();
        return await scope.Resolve<StandingReader>().GetAsync(agentId, Ct);
    }
}
