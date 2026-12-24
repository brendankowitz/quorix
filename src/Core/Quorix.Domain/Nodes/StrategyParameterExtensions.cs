// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Nodes;

/// <summary>Which way each strategy parameter moves to make a strategy more conservative.</summary>
public static class StrategyParameterExtensions
{
    /// <summary>
    /// +1 when raising the parameter tightens the strategy (a floor or required return), -1 when
    /// lowering it does (a ceiling, size or stop distance).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a defined parameter.</exception>
    public static int TighteningSign(this StrategyParameter parameter) => parameter switch
    {
        StrategyParameter.RequiredReturn => 1,
        StrategyParameter.MaxWeightPct => -1,
        StrategyParameter.SpeculationSleevePct => -1,
        StrategyParameter.MinMarketCapUsd => 1,
        StrategyParameter.MinYearsReported => 1,
        StrategyParameter.AltmanZFloor => 1,
        StrategyParameter.PriceToValueCeiling => -1,
        StrategyParameter.NroeSpreadFloor => 1,
        StrategyParameter.MarginOfSafety => 1,
        StrategyParameter.StopLossPct => -1,
        StrategyParameter.MaxPayoutRatio => -1,
        StrategyParameter.MaxNetDebtToEbitda => -1,

        // More cash is less money in the market.
        StrategyParameter.IdleCashPct => 1,
        _ => throw new ArgumentOutOfRangeException(nameof(parameter), parameter, "Unknown strategy parameter."),
    };

    /// <summary>The snake_case name used in JSON, for example <c>required_return</c>.</summary>
    public static string WireName(this StrategyParameter parameter) =>
        string.Concat(parameter.ToString().Select((c, i) =>
            char.IsUpper(c) ? (i == 0 ? char.ToLowerInvariant(c).ToString() : "_" + char.ToLowerInvariant(c)) : c.ToString()));
}
