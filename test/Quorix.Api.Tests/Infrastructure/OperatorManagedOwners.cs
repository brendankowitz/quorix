// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Microsoft.Extensions.DependencyInjection;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Api.Tests.Infrastructure;

/// <summary>
/// Owners as the removed operator claim path left them in storage: an owner bound to a label, with no passkey,
/// holding agents whose claim tickets record an operator redemption. Nothing creates these any more; the tests
/// store them directly to cover the takeover such owners still need.
/// </summary>
public static class OperatorManagedOwners
{
    /// <summary>Binds <paramref name="agent"/> to the owner <paramref name="label"/> names, creating the owner if it is new, and returns the owner's ID.</summary>
    public static async Task<QxId> ClaimAsync(ApiFactory factory, TestAgent agent, string label)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(agent);
        CancellationToken ct = TestContext.Current.CancellationToken;
        IServiceProvider services = factory.Services;
        IOwnerStore owners = services.GetRequiredService<IOwnerStore>();
        IAgentStore agents = services.GetRequiredService<IAgentStore>();
        DateTimeOffset now = factory.Clock.GetUtcNow();
        QxId agentId = QxId.Parse(agent.AgentId["ag_".Length..]);

        OperatorOwnerLabel.TryParse(label, out OperatorOwnerLabel? parsed).ShouldBeTrue();
        QxId ownerId = await owners.BindOperatorOwnerAsync(parsed!, services.GetRequiredService<IQxIdGenerator>().NewId(), ct);
        if (await owners.GetAsync(ownerId, ct) is null)
        {
            await owners.CreateAsync(new Owner(ownerId, parsed!.DisplayName, IdentityVerified: false, now), ct);
        }

        (await services.GetRequiredService<IAgentClaimStore>().TryRedeemAsync(agentId, AgentClaimRedemption.ByOperator(ownerId, now, "github:operator"), ct)).ShouldBe(ClaimRedemption.Redeemed);
        (await owners.TryReserveAgentSlotAsync(ownerId, agentId, 3, ct)).ShouldBeTrue();
        Versioned<Agent> stored = (await agents.GetAsync(agentId, ct)).ShouldNotBeNull();
        (await agents.ConfirmHandleAsync(stored.Value.Handle, agentId, ct)).ShouldBeTrue();
        (await agents.UpdateAsync(stored.Value.WithOwner(ownerId, now), stored.Version, ct)).Status.ShouldBe(ConditionalWriteStatus.Updated);
        return ownerId;
    }
}
