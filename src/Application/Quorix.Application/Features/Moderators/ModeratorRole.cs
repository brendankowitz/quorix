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
    /// True when the operator gave the owner the role and no owner ban is in force against it. A banned owner
    /// keeps the role row but cannot use it: someone the platform has banned does not decide appeals or sanction
    /// networks. Read from the enforcement history, like every other standing decision, so it holds from the
    /// moment the ban is recorded and ends when the ban ends or is overturned.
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
        return !StandingPolicy.InForce(history, now).Any(action => action.Step == SanctionStep.OwnerBan);
    }
}
