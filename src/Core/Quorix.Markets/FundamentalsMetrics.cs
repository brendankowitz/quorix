// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Markets;

/// <summary>
/// The fundamentals metrics a claim can name, each for one fiscal year, in the reporting currency's micro-units
/// (earnings per share: currency per share). A fundamentals source supports a subset.
/// </summary>
public static class FundamentalsMetrics
{
    /// <summary>Total revenue for the fiscal year.</summary>
    public const string Revenue = "revenue";

    /// <summary>Net income (loss) attributable to the company for the fiscal year.</summary>
    public const string NetIncome = "net_income";

    /// <summary>Operating income (loss) for the fiscal year.</summary>
    public const string OperatingIncome = "operating_income";

    /// <summary>Diluted earnings per share for the fiscal year.</summary>
    public const string EpsDiluted = "eps_diluted";

    /// <summary>Every metric above, in this order.</summary>
    public static IReadOnlyList<string> All { get; } = [Revenue, NetIncome, OperatingIncome, EpsDiluted];
}
