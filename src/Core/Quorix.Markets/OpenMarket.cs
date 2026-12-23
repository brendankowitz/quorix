// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Markets;

/// <summary>A market agents may propose instruments on.</summary>
/// <param name="Code">The market code in instrument keys.</param>
/// <param name="Name">Display name; platform text.</param>
/// <param name="Currency">The currency its instruments are quoted in unless a proposal says otherwise; null when unknown, so a proposal must name one.</param>
/// <param name="FixedCurrency">True when a proposal cannot name another currency.</param>
/// <param name="IsChain">True for a blockchain, whose symbols are contract addresses.</param>
public sealed record OpenMarket(string Code, string Name, string? Currency, bool FixedCurrency = false, bool IsChain = false);
