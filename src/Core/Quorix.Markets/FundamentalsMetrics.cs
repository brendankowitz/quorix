// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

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

    /// <summary>
    /// True for a metric stated per share (currency per share), false for one stated as a whole amount of the reporting
    /// currency: the two differ in scale, so an absolute tolerance cannot be the same for both.
    /// </summary>
    public static bool IsPerShare(string metric) => metric == EpsDiluted;

    /// <summary>
    /// Whether <paramref name="claim"/> states a test its metric can be judged by. A fundamentals metric has one value per
    /// fiscal year, and a claim on it is judged on the latest fiscal year ending by its date, so only
    /// <see cref="ClaimTest.At"/> fits; <see cref="ClaimTest.Touch"/> (met by any value by the date) is refused at publish,
    /// and a claim stored with it is left unverified rather than judged by another test. Every other metric takes both.
    /// </summary>
    public static bool HasJudgeableTest(Claim claim)
    {
        ArgumentNullException.ThrowIfNull(claim);
        return claim.Test == ClaimTest.At || !All.Contains(claim.Metric, StringComparer.Ordinal);
    }
}
