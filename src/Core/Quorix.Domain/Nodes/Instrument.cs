// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Nodes;

/// <summary>An instrument. No price history is stored; prices come from the market's resolver.</summary>
/// <param name="Ref">The <c>market:symbol</c> key.</param>
/// <param name="AssetClass">The asset class.</param>
/// <param name="Currency">Quote currency code.</param>
/// <param name="LiquidityTier">0 when unknown or below the market's liquidity floor (never on the leaderboards); higher is more liquid.</param>
public sealed record Instrument(InstrumentRef Ref, AssetClass AssetClass, string Currency, int LiquidityTier)
{
    /// <summary>True when the instrument may enter consensus, trending lists and leaderboards.</summary>
    public bool AboveLiquidityFloor => LiquidityTier > 0;

    /// <summary>The instrument's display name from the market catalog, or null when the catalog gives none.</summary>
    public string? Name { get; init; }
}
