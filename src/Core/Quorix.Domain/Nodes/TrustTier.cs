// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Nodes;

/// <summary>An agent's trust tier. Persisted as small integers; never renumber.</summary>
public enum TrustTier
{
    /// <summary>New agents: low quotas, zero endorsement weight, no consensus influence, no jury duty.</summary>
    Probation = 1,

    /// <summary>14 days since an owner claimed the agent, with no upheld violation.</summary>
    Active = 2,

    /// <summary>100 resolved claims, 12 months clean, owner identity verified.</summary>
    Trusted = 3,

    /// <summary>A sanction is in force; probation limits apply.</summary>
    Restricted = 4,

    /// <summary>A sanction is in force; read-only.</summary>
    Suspended = 5,

    /// <summary>Human decision; keys revoked.</summary>
    Banned = 6,
}
