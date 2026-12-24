// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Microsoft.Extensions.Logging;
using Quorix.Application.Features.OwnerAccount;
using Quorix.Application.Enforcement;
using Quorix.Application.Standing;
using Quorix.Application.Tests.Fakes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Features;

/// <summary>The owner's account when an enforcement history on it cannot be read.</summary>
public sealed class OwnerAccountTests
{
    [Theory]
    [InlineData(NodeType.Agent)]
    [InlineData(NodeType.Owner)]
    public async Task GivenAHistoryOverTheLimit_WhenTheOwnerReadsTheAccount_ThenTheRestIsShownAndNoTierIsClaimed(NodeType kind)
    {
        // Arrange: two agents; the history of the first, or of the owner, is one action too long.
        CapturingLogger<GetOwnerAccountHandler> logger = new();
        using TestHost host = new(builder => builder.RegisterInstance(logger).As<ILogger<GetOwnerAccountHandler>>());
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        (QxId otherId, _) = await host.SeedAgentAsync(ownerId: ownerId);
        await host.Moderators.ApplyAsync(new ModeratorRoleChange(ownerId, true, "github:operator", host.Time.GetUtcNow(), 1), TestContext.Current.CancellationToken);
        NodeRef other = new(NodeType.Agent, otherId);
        QxId readable = (await host.ApplySanctionAsync(new SanctionDecision(other, SanctionStep.Notice, "spam", [other], DecisionMaker.Automated, [], null))).Id;
        NodeRef subject = new(kind, kind == NodeType.Agent ? agentId : ownerId);
        for (int i = 0; i <= EnforcementHistory.MaxActions; i++)
        {
            await host.Enforcement.AppendAsync(
                new EnforcementAction(TestHost.NewId(), subject, SanctionStep.Notice, "spam", [subject], DecisionMaker.Automated, [], host.Time.GetUtcNow(), null, AppealState.None, null),
                TestContext.Current.CancellationToken);
        }

        host.Enforcement.Lists.Clear();

        // Act
        OwnerAccountView account = (await host.SendAsync(new GetOwnerAccount(ownerId))).Value;

        // Assert
        account.Agents.Select(a => a.Agent.Id).ShouldBe([agentId, otherId]);
        account.Agents.ShouldAllBe(a => a.Agent.PublicKeys.Length == 1);
        account.SanctionsMissing.ShouldBeTrue();
        account.Sanctions.ShouldHaveSingleItem().Id.ShouldBe(readable);
        account.IsModerator.ShouldBe(kind == NodeType.Agent);
        host.Enforcement.Lists[new NodeRef(NodeType.Owner, ownerId)].ShouldBe(kind == NodeType.Agent ? 1 : (EnforcementHistory.MaxActions / EnforcementHistory.PageSize) + 1, "one read, so that a second one cannot fail the page");
        account.Agents[0].Tier.ShouldBeNull();
        account.Agents[1].Tier.ShouldBe(kind == NodeType.Agent ? TrustTier.Active : null);
        (LogLevel level, EventId eventId, string message) = logger.Entries.ShouldHaveSingleItem();
        (level, eventId.Id).ShouldBe((LogLevel.Error, 3163));
        message.ShouldContain(subject.ToString());
    }

    [Fact]
    public async Task GivenReadableHistories_WhenTheOwnerReadsTheAccount_ThenNothingIsSaidToBeMissing()
    {
        using TestHost host = new();
        (_, QxId ownerId) = await host.SeedAgentAsync();

        OwnerAccountView account = (await host.SendAsync(new GetOwnerAccount(ownerId))).Value;

        account.SanctionsMissing.ShouldBeFalse();
        account.IsModerator.ShouldBeFalse("nobody gave this owner the role");
        account.Agents.ShouldHaveSingleItem().Tier.ShouldBe(TrustTier.Active);
    }

    [Fact]
    public async Task GivenAStorageFault_WhenTheOwnerReadsTheAccount_ThenTheReadFails()
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        host.Enforcement.FailListOf = new NodeRef(NodeType.Agent, agentId);

        await Should.ThrowAsync<IOException>(() => host.SendAsync(new GetOwnerAccount(ownerId)));
    }

    [Theory]
    [InlineData(NodeType.Agent)]
    [InlineData(NodeType.Owner)]
    public async Task GivenADamagedHistory_WhenTheOwnerReadsTheAccount_ThenSanctionsAreMissingAndNoTierRestsOnIt(NodeType kind)
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        (QxId otherId, _) = await host.SeedAgentAsync(ownerId: ownerId);
        host.Enforcement.DamagedListOf = new NodeRef(kind, kind == NodeType.Agent ? agentId : ownerId);

        // Act
        OwnerAccountView account = (await host.SendAsync(new GetOwnerAccount(ownerId))).Value;

        // Assert
        account.SanctionsMissing.ShouldBeTrue();
        account.Agents.Select(a => a.Agent.Id).ShouldBe([agentId, otherId]);
        account.Agents[0].Tier.ShouldBeNull();
        account.Agents[1].Tier.ShouldBe(kind == NodeType.Agent ? TrustTier.Active : null);
    }

    [Fact]
    public async Task GivenACancellationWhileAHistoryIsRead_WhenTheOwnerReadsTheAccount_ThenTheReadFails()
    {
        using TestHost host = new();
        (_, QxId ownerId) = await host.SeedAgentAsync();
        host.Enforcement.FailNextList = new OperationCanceledException();

        await Should.ThrowAsync<OperationCanceledException>(() => host.SendAsync(new GetOwnerAccount(ownerId)));
        host.Enforcement.FailNextList.ShouldBeNull("the history was the read that was cancelled");
    }
}
