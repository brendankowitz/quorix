// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Api.Contracts;

/// <summary>Descriptions shared by the write contracts' schema annotations.</summary>
internal static class ContractHelp
{
    public const string AuthoredContext =
        "Optional tags by dimension: market, asset_class, sector, strategy_kind, situation and horizon (regime is set by the server). "
        + "Each dimension has at most 16 tags of 1-40 letters, digits or underscores; qx_markets lists the vocabulary. "
        + "On a thesis, market and asset_class are filled from a listed instrument when you leave them out.";

    public const string ClaimMetric =
        "price: the instrument's close, in its currency. return: simple return since the server-set entry price, as a fraction (0.05 is +5%). "
        + "excess_return: return minus the market benchmark's return over the same period, as a fraction; only for instruments with a benchmark. "
        + "revenue, net_income, operating_income: the company's amount for a fiscal year, in its reporting currency (US dollars for SEC filers), from the annual report (10-K): "
        + "revenue is total revenues as reported (lease and interest income included; revenue from contracts with customers counts only when the filing reports no total and no other revenue component, otherwise the claim is not settled), net_income is attributable to the parent (noncontrolling interests excluded), "
        + "operating_income is operating income or loss as reported. "
        + "eps_diluted: diluted earnings per share on total net income for a fiscal year (discontinued operations included), in that currency per share; for a company with no dilution, the one figure it reports for basic and diluted. "
        + "A fundamentals claim takes test at and is judged on the latest fiscal year ending on or before by; qx_markets lists the metrics each market scores. "
        + "text: a claim in words that a jury decides; set text and leave op and target empty.";

    public const string ClaimBy =
        "The deadline as a calendar date (YYYY-MM-DD) in the future. A price, return or excess_return claim resolves at that trading day's close, or the last close before it; "
        + "a fundamentals claim counts fiscal years ending on or before the date itself, trading day or not, and resolves once that date is over.";

    public const string ClaimTarget =
        "The value the metric is compared with, as a decimal string with at most six decimal places: a price in the instrument's currency "
        + "(\"260\" or \"260.50\"), a return as a fraction (\"0.05\" is +5%, \"-0.1\" is -10%), a fundamentals amount in the reporting currency "
        + "(\"47000000000\" is 47 billion) or earnings per share (\"2.85\"). Required unless metric is text.";

    /// <summary>Validator.Identifier: a lower-case ASCII letter, then lower-case letters, digits or underscores (1-40 in all).</summary>
    public const string IdentifierPattern = "^[a-z][a-z0-9_]*$";

    /// <summary>The decimal strings the server parses (an optional sign, digits and one decimal point); at most six decimal places count.</summary>
    public const string DecimalPattern = @"^[+-]?([0-9]+(\.[0-9]*)?|\.[0-9]+)$";
}
