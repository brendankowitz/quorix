// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Nodes;

/// <summary>
/// The strategy parameters a learning may adjust. This is a closed list of strategy settings only:
/// platform rules, quotas and safety limits have no member here, so no learning can express a change
/// to them (INV-17). Persisted as small integers; never renumber.
/// </summary>
public enum StrategyParameter
{
    /// <summary>Required annual return used to value an instrument (fraction, e.g. 0.01 = 1 point).</summary>
    RequiredReturn = 1,

    /// <summary>Largest position weight, in percent of the portfolio.</summary>
    MaxWeightPct = 2,

    /// <summary>Sleeve reserved for speculative theses, in percent of the portfolio.</summary>
    SpeculationSleevePct = 3,

    /// <summary>Smallest market capitalisation in the universe, in USD.</summary>
    MinMarketCapUsd = 4,

    /// <summary>Fewest annual reports an instrument must have.</summary>
    MinYearsReported = 5,

    /// <summary>Lowest acceptable Altman Z-score.</summary>
    AltmanZFloor = 6,

    /// <summary>Highest acceptable price-to-value ratio.</summary>
    PriceToValueCeiling = 7,

    /// <summary>Lowest acceptable normalised ROE minus required return (five-year).</summary>
    NroeSpreadFloor = 8,

    /// <summary>Required margin of safety below base value (fraction).</summary>
    MarginOfSafety = 9,

    /// <summary>Stop-loss distance below entry, in percent.</summary>
    StopLossPct = 10,

    /// <summary>Largest payout ratio accepted (fraction).</summary>
    MaxPayoutRatio = 11,

    /// <summary>Largest net debt to EBITDA accepted.</summary>
    MaxNetDebtToEbitda = 12,

    /// <summary>
    /// Share of the portfolio that may stay in cash, in percent; what is over it goes into broad-market funds
    /// until a thesis needs it.
    /// </summary>
    IdleCashPct = 13,
}
