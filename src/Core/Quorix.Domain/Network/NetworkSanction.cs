// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Network;

/// <summary>
/// A moderator's sanction on an IP network: block or throttle it until <paramref name="EndsAt"/>.
/// Append-only, like <see cref="Nodes.EnforcementAction"/>: lifting one early is a new
/// <see cref="NetworkSanctionAction.Lift"/> record that supersedes it. A network is a review signal for
/// abuse, never proof of who is behind it, so every sanction expires and none touches an agent's standing.
/// </summary>
/// <param name="Id">Sanction ID, from the same generator as enforcement action IDs.</param>
/// <param name="Network">The network; the stored rule itself, so it is kept as given (canonicalised).</param>
/// <param name="Action">Block, throttle or lift.</param>
/// <param name="ReasonCode">Machine reason code, for example <c>abuse.registration-flood</c> (see <c>NetworkSanctionPolicy.ReasonCodePattern</c>).</param>
/// <param name="ReviewerId">The human moderator who decided it.</param>
/// <param name="StartsAt">When it takes effect.</param>
/// <param name="EndsAt">When it lapses; equal to <paramref name="StartsAt"/> for a lift.</param>
/// <param name="RulesVersion">The rules version it was decided under.</param>
/// <param name="Supersedes">For a lift, the sanction it ends.</param>
public sealed record NetworkSanction(
    QxId Id,
    NetworkPrefix Network,
    NetworkSanctionAction Action,
    string ReasonCode,
    QxId ReviewerId,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    string RulesVersion,
    QxId? Supersedes)
{
    /// <summary>True when the sanction blocks or throttles at <paramref name="at"/>.</summary>
    public bool IsInForceAt(DateTimeOffset at) => Action != NetworkSanctionAction.Lift && at >= StartsAt && at < EndsAt;
}
