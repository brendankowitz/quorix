// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Application.Enforcement;
using Quorix.Application.Features.AddAgentKey;
using Quorix.Application.Features.Appeals;
using Quorix.Application.Features.NetworkSanctions;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Network;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Tests.Features;

public sealed class OwnerAndModeratorTests
{
    [Fact]
    public async Task GivenOwnersAgent_WhenAKeyIsAdded_ThenItIsStoredWithItsThumbprintAndAddingItAgainChangesNothing()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        ImmutableArray<byte> key = Key(7);

        // Act
        QxResult<KeyAdded> added = await host.SendAsync(new AddAgentKey(ownerId, agentId, key));
        QxResult<KeyAdded> again = await host.SendAsync(new AddAgentKey(ownerId, agentId, key));

        // Assert
        added.IsSuccess.ShouldBeTrue(added.Error?.ToString());
        added.Value.Thumbprint.ShouldBe(new AgentPublicKey(key, host.Time.GetUtcNow()).Thumbprint);
        added.Value.KeyCount.ShouldBe(2);
        again.Value.KeyCount.ShouldBe(2);
        host.Agents.All.Single(a => a.Id == agentId).PublicKeys.Length.ShouldBe(2);
    }

    [Fact]
    public async Task GivenAnotherOwnersAgent_WhenAKeyIsAdded_ThenItReadsAsMissing()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();

        // Act
        QxResult<KeyAdded> result = await host.SendAsync(new AddAgentKey(TestHost.NewId(), agentId, Key(7)));

        // Assert
        result.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.NotFound);
    }

    [Fact]
    public async Task GivenAgentWithTenKeys_WhenAnotherIsAdded_ThenItIsRefused()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        for (byte i = 2; i <= AddAgentKey.MaxKeys; i++)
        {
            (await host.SendAsync(new AddAgentKey(ownerId, agentId, Key(i)))).IsSuccess.ShouldBeTrue();
        }

        // Act
        QxResult<KeyAdded> result = await host.SendAsync(new AddAgentKey(ownerId, agentId, Key(99)));

        // Assert
        result.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Conflict);
    }

    [Fact]
    public async Task GivenMalformedKey_WhenAdded_ThenValidationRefusesIt()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();

        // Act
        QxResult<KeyAdded> result = await host.SendAsync(new AddAgentKey(ownerId, agentId, [1, 2, 3]));

        // Assert
        result.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Invalid);
    }

    [Fact]
    public async Task GivenSanctionOnAnotherOwnersAgent_WhenAppealed_ThenItReadsAsMissing()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        NodeRef agent = new(NodeType.Agent, agentId);
        EnforcementAction action = await host.ApplySanctionAsync(new SanctionDecision(agent, SanctionStep.Suspension, "spam", [agent], DecisionMaker.Human, [TestHost.NewId()], TimeSpan.FromDays(7)));

        // Act
        QxResult<EnforcementAction> stranger = await host.SendAsync(new RequestAppeal(TestHost.NewId(), agent, action.Id));
        QxResult<EnforcementAction> owner = await host.SendAsync(new RequestAppeal(ownerId, agent, action.Id));

        // Assert
        stranger.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.NotFound);
        owner.IsSuccess.ShouldBeTrue(owner.Error?.ToString());
        owner.Value.Appeal.ShouldBe(AppealState.Requested);
    }

    [Fact]
    public async Task GivenOpenAppeal_WhenAnUninvolvedModeratorOverturnsIt_ThenTheOutcomeIsRecorded()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        NodeRef agent = new(NodeType.Agent, agentId);
        EnforcementAction action = await host.ApplySanctionAsync(new SanctionDecision(agent, SanctionStep.Suspension, "spam", [agent], DecisionMaker.Human, [TestHost.NewId()], TimeSpan.FromDays(7)));
        await host.SendAsync(new RequestAppeal(ownerId, agent, action.Id));

        // Act
        QxResult<EnforcementAction> decided = await host.SendAsync(new DecideAppeal(TestHost.NewId(), agent, action.Id, Overturn: true));

        // Assert
        decided.IsSuccess.ShouldBeTrue(decided.Error?.ToString());
        decided.Value.Appeal.ShouldBe(AppealState.Overturned);
    }

    [Fact]
    public async Task GivenModerator_WhenANetworkIsBlocked_ThenTheSanctionIsStoredInForceAndLogged()
    {
        // Arrange
        using TestHost host = new();
        QxId moderator = TestHost.NewId();

        // Act
        QxResult<NetworkSanction> result = await host.SendAsync(new ApplyNetworkSanction(moderator, NetworkPrefix.Parse("203.0.113.0/24"), NetworkSanctionAction.Block, "abuse.scraping", TimeSpan.FromDays(1)));

        // Assert
        result.IsSuccess.ShouldBeTrue(result.Error?.ToString());
        NetworkSanction sanction = result.Value;
        (sanction.ReviewerId, sanction.RulesVersion, sanction.EndsAt - sanction.StartsAt).ShouldBe((moderator, TestHost.RulesVersion, TimeSpan.FromDays(1)));
        (await host.NetworkSanctions.ListInForceAsync(host.Time.GetUtcNow(), TestContext.Current.CancellationToken)).ShouldBe([sanction]);
        host.Log.All.ShouldHaveSingleItem().Node.ShouldBe(new NodeRef(NodeType.EnforcementAction, sanction.Id));
    }

    [Theory]
    [InlineData("10.0.0.0/8", "abuse", 1)]
    [InlineData("2001:db8::/16", "abuse", 1)]
    [InlineData("203.0.113.0/24", "Bad Reason", 1)]
    [InlineData("203.0.113.0/24", "abuse", 0)]
    [InlineData("203.0.113.0/24", "abuse", 91)]
    public async Task GivenTooWideNetworkBadReasonOrDuration_WhenApplied_ThenValidationRefusesIt(string network, string reason, int days)
    {
        // Arrange
        using TestHost host = new();

        // Act
        QxResult<NetworkSanction> result = await host.SendAsync(new ApplyNetworkSanction(TestHost.NewId(), NetworkPrefix.Parse(network), NetworkSanctionAction.Throttle, reason, TimeSpan.FromDays(days)));

        // Assert
        result.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Invalid);
        host.NetworkSanctions.All.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenInForceSanction_WhenLifted_ThenItIsNoLongerInForceAndALiftIsLoggedOnce()
    {
        // Arrange
        using TestHost host = new();
        QxResult<NetworkSanction> applied = await host.SendAsync(new ApplyNetworkSanction(TestHost.NewId(), NetworkPrefix.Parse("2001:db8:1:2::/64"), NetworkSanctionAction.Throttle, "abuse.signatures", TimeSpan.FromHours(1)));

        // Act
        QxResult<NetworkSanction> lifted = await host.SendAsync(new LiftNetworkSanction(TestHost.NewId(), applied.Value.Id, "false-positive"));
        QxResult<NetworkSanction> again = await host.SendAsync(new LiftNetworkSanction(TestHost.NewId(), applied.Value.Id, "false-positive"));

        // Assert
        lifted.IsSuccess.ShouldBeTrue(lifted.Error?.ToString());
        lifted.Value.Supersedes.ShouldBe(applied.Value.Id);
        again.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.NotFound);
        (await host.NetworkSanctions.ListInForceAsync(host.Time.GetUtcNow(), TestContext.Current.CancellationToken)).ShouldBeEmpty();
        host.Log.All.Count.ShouldBe(2);
    }

    private static ImmutableArray<byte> Key(byte seed) => [.. Enumerable.Range(seed, AgentPublicKey.Ed25519KeyLength).Select(i => (byte)(i * 7 + 1))];
}
