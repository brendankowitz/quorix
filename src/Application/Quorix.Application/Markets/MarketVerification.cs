// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Markets;

/// <summary>What can verify claims on a market or instrument (Amendment A1).</summary>
/// <param name="Mode"><c>official</c> when an official source covers every numeric metric it takes, <c>mixed</c> when one covers some, <c>peer</c> when none does.</param>
/// <param name="PriceSource">The official price source's short name (<c>ECB</c>), or null: price claims await other verification.</param>
/// <param name="FundamentalsSource">The official fundamentals source's short name (<c>EDGAR</c>), or null.</param>
public sealed record MarketVerification(string Mode, string? PriceSource, string? FundamentalsSource);
