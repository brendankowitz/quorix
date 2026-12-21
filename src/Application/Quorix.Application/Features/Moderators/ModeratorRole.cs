// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Moderators;

/// <summary>Whether an owner may act as a moderator right now.</summary>
public static class ModeratorRole
{
    /// <summary>
    /// True when the operator gave the owner the role and no owner ban or suspension is in force against it. Such
    /// an owner keeps the role row but cannot use it: someone the platform has banned or suspended (the 72-hour
    /// suspension after an agent's confirmed serious breach, for one) does not decide appeals or sanction
    /// networks meanwhile. Read from the enforcement history, like every other standing decision, so it holds from
    /// the moment the sanction is recorded and ends when the sanction ends or is overturned. A rate restriction
    /// does not pause the role.
    /// </summary>
    public static async Task<bool> IsActiveAsync(IModeratorStore moderators, IEnforcementStore enforcement, QxId ownerId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(moderators);
        ArgumentNullException.ThrowIfNull(enforcement);
        if (await moderators.GetAsync(ownerId, cancellationToken) is null)
        {
            return false;
        }

        IReadOnlyList<EnforcementAction> history = await EnforcementHistory.ReadAllAsync(enforcement, new NodeRef(NodeType.Owner, ownerId), cancellationToken);

        // The stored tier is not the question here, so the policy starts from a tier no sanction produces.
        return StandingPolicy.EffectiveTier(TrustTier.Active, StandingPolicy.InForce(history, now)) is not (TrustTier.Banned or TrustTier.Suspended);
    }
}
