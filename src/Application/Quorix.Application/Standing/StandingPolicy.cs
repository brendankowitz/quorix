// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Standing;

/// <summary>Pure rules that turn stored tiers and the enforcement history into an effective tier.</summary>
public static class StandingPolicy
{
    /// <summary>
    /// The time to judge a history at that was read before <paramref name="now"/>: not before its latest action starts.
    /// Every sanction starts when it is decided, so a stored one has started, whatever the clock of this machine says.
    /// </summary>
    public static DateTimeOffset TimeOf(IEnumerable<EnforcementAction> actions, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(actions);
        return actions.Select(a => a.StartsAt).Append(now).Max();
    }

    /// <summary>
    /// The actions in force at <paramref name="at"/>: not superseded by a later action in the list, not
    /// overturned on appeal, and inside their start and end times. Newest first.
    /// </summary>
    public static ImmutableArray<EnforcementAction> InForce(IEnumerable<EnforcementAction> actions, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(actions);
        EnforcementAction[] all = [.. actions];
        HashSet<Domain.Identifiers.QxId> superseded = [.. all.Where(a => a.Supersedes is not null).Select(a => a.Supersedes!.Value)];
        return
        [
            .. all.Where(a => !superseded.Contains(a.Id) && a.Appeal != AppealState.Overturned && a.IsInForceAt(at))
                .OrderByDescending(a => a.StartsAt)
                .ThenByDescending(a => a.Id),
        ];
    }

    /// <summary>
    /// Combines the stored tier with sanctions in force on the agent and on its owner. Bans beat
    /// suspensions, which beat rate restrictions; an owner-level suspension pauses every agent of the owner.
    /// </summary>
    public static TrustTier EffectiveTier(TrustTier stored, IEnumerable<EnforcementAction> inForce)
    {
        ArgumentNullException.ThrowIfNull(inForce);
        EnforcementAction[] actions = [.. inForce];

        if (stored == TrustTier.Banned || actions.Any(a => a.Step is SanctionStep.AgentBan or SanctionStep.OwnerBan))
        {
            return TrustTier.Banned;
        }

        if (stored == TrustTier.Suspended || actions.Any(a => a.Step == SanctionStep.Suspension))
        {
            return TrustTier.Suspended;
        }

        if (stored == TrustTier.Restricted || actions.Any(a => a.Step == SanctionStep.RateRestriction))
        {
            return TrustTier.Restricted;
        }

        return stored;
    }
}
