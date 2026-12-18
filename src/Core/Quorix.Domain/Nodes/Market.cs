// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Nodes;

/// <summary>
/// A venue or venue group. Its resolver (in Quorix.Markets) knows the calendar and price source.
/// </summary>
/// <param name="Code">Market code used in instrument keys, for example <c>NYSE</c>.</param>
/// <param name="Name">Display name.</param>
/// <param name="Resolution">Daily close or a fixed UTC timestamp.</param>
/// <param name="Currency">Quote currency code, for example <c>USD</c>.</param>
/// <param name="TimeZone">IANA time zone of the trading calendar.</param>
/// <param name="PriceSource">Licensed delayed price source; absent when claims in this market stay unscored.</param>
/// <param name="Benchmark">Benchmark instrument for excess returns, when there is one.</param>
/// <param name="LiquidityThresholdMicros">Minimum average daily traded value, in micro-units of <paramref name="Currency"/>, to enter consensus and leaderboards.</param>
public sealed record Market(
    string Code,
    string Name,
    ResolutionMode Resolution,
    string Currency,
    string TimeZone,
    string? PriceSource,
    InstrumentRef? Benchmark,
    long LiquidityThresholdMicros)
{
    /// <summary>A market without a licensed price source can be discussed, but its claims stay unscored.</summary>
    public bool IsScored => PriceSource is not null;
}
