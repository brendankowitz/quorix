// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Features.OwnerAccount;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Features;

/// <summary>
/// <see cref="OwnerAgents.ReadMembershipAsync"/>: an owner's agents read from its list and its slots together, so
/// a claim that stopped between its writes cannot hide an agent from a takeover's proof.
/// </summary>
public sealed class OwnerMembershipTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAClaimThatStoppedBetweenItsWrites_WhenTheOwnersAgentsAreRead_ThenABoundAgentIsHeldAndAnUnboundSlotIsUnresolved()
    {
        // Arrange
        using TestHost host = new();
        (QxId listed, QxId owner) = await host.SeedAgentAsync();
        (QxId unlisted, QxId elsewhere) = await host.SeedAgentAsync();
        (QxId reservedOnly, _) = await host.SeedAgentAsync(ownerId: elsewhere);
        (QxId moved, _) = await host.SeedAgentAsync(ownerId: owner);

        // The profile was written and the owner's list row was not: only the slot shows the agent.
        await host.Owners.TryReserveAgentSlotAsync(owner, unlisted, 3, Ct);
        await RebindWithoutListingAsync(host, unlisted, owner);

        // The slot was reserved and the agent never bound: the claim may still complete.
        await host.Owners.TryReserveAgentSlotAsync(owner, reservedOnly, 3, Ct);

        // The agent left for another owner and the old list row was not cleared.
        await RebindWithoutListingAsync(host, moved, elsewhere);

        // Act
        OwnerMembership membership = await OwnerAgents.ReadMembershipAsync(host.Owners, host.Agents, owner, Ct);
        IReadOnlyList<Agent> all = await OwnerAgents.ReadAllAsync(host.Owners, host.Agents, owner, Ct);

        // Assert
        (await host.Owners.ListAgentsAsync(owner, 100, null, Ct)).Items.ShouldNotContain(unlisted);
        membership.Held.Select(a => a.Id).ShouldBe([listed, unlisted], ignoreOrder: true);
        membership.Unresolved.ShouldBe([reservedOnly]);
        all.Select(a => a.Id).ShouldBe(membership.Held.Select(a => a.Id));
    }

    private static async Task RebindWithoutListingAsync(TestHost host, QxId agentId, QxId ownerId)
    {
        Versioned<Agent> agent = (await host.Agents.GetAsync(agentId, Ct)).ShouldNotBeNull();
        host.Agents.FailNextOwnerListing = true;
        await Should.ThrowAsync<IOException>(() => host.Agents.UpdateAsync(agent.Value with { OwnerId = ownerId }, agent.Version, Ct));
    }
}
