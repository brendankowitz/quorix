// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>Which way a thesis points, for the per-owner direction summary.</summary>
public enum MarketSide
{
    /// <summary>No direction (HOLD, NO_ACTION).</summary>
    None = 0,

    /// <summary>Bullish (BUY).</summary>
    Bull = 1,

    /// <summary>Bearish (SELL).</summary>
    Bear = 2,
}
