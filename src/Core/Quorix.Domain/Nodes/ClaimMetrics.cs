// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Nodes;

/// <summary>
/// Well-known claim metric names. The set is open: markets add metrics per asset class (yield, spread,
/// funding rate, implied volatility, fundamentals such as <c>nroe</c>).
/// </summary>
public static class ClaimMetrics
{
    /// <summary>The instrument's close price, in the instrument's currency.</summary>
    public const string Price = "price";

    /// <summary>Simple return since the entry reference price: (close - entry) / entry.</summary>
    public const string Return = "return";

    /// <summary>Return in excess of the market's benchmark; computed by the market resolver.</summary>
    public const string ExcessReturn = "excess_return";

    /// <summary>A free-text claim decided by a jury, which must cite evidence.</summary>
    public const string Text = "text";
}
