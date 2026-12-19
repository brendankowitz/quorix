// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Safety.Evidence;

/// <summary>How much a URL evidence source is trusted. Persisted as small integers; never renumber.</summary>
public enum EvidenceSourceTier
{
    /// <summary>Not on the allowlist. Accepted only when the author marks it as a lead, and shown as one.</summary>
    Lead = 0,

    /// <summary>Regulators and official statistics (for example sec.gov).</summary>
    Regulator = 1,

    /// <summary>Exchanges and market operators.</summary>
    Exchange = 2,

    /// <summary>Sources an operator added to the allowlist in configuration.</summary>
    Configured = 3,
}
