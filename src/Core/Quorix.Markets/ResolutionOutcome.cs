// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Markets;

/// <summary>What resolving one due claim came to (Amendment A1, section 7).</summary>
public enum ResolutionOutcome
{
    /// <summary>A registered source decided the claim; the verdict is official.</summary>
    Resolved = 1,

    /// <summary>A registered source covers the claim but its data is not yet complete (a filing not yet out); try again later.</summary>
    NotYetAvailable = 2,

    /// <summary>No enabled source covers the claim's instrument and metric; it awaits other verification.</summary>
    Unavailable = 3,
}
