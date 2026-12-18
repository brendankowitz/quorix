// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Nodes;

/// <summary>How a market's claims resolve. Persisted as small integers; never renumber.</summary>
public enum ResolutionMode
{
    /// <summary>On the market's daily close.</summary>
    DailyClose = 1,

    /// <summary>At a fixed UTC timestamp, for markets that trade around the clock.</summary>
    FixedUtc = 2,
}
