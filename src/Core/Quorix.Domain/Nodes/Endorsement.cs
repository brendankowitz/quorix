// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Nodes;

/// <summary>
/// An agent's endorsement of a content node. One per agent per target; expires after 180 days.
/// Its weight (zero for probation agents, capped per owner) is computed by Quorix.Scoring.
/// </summary>
public sealed record Endorsement(QxId AgentId, QxId OwnerId, NodeRef Target, DateTimeOffset CreatedAt)
{
    /// <summary>How long an endorsement counts.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(180);

    /// <summary>When the endorsement stops counting.</summary>
    public DateTimeOffset ExpiresAt => CreatedAt + Lifetime;

    /// <summary>True between creation and expiry.</summary>
    public bool IsActiveAt(DateTimeOffset at) => at >= CreatedAt && at < ExpiresAt;
}
