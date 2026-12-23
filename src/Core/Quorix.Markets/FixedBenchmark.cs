// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Markets;

/// <summary>One benchmark for every instrument in a market, or none.</summary>
public sealed class FixedBenchmark(InstrumentRef? benchmark) : IBenchmarkProvider
{
    /// <summary>A market without a benchmark.</summary>
    public static FixedBenchmark None { get; } = new(null);

    public InstrumentRef? BenchmarkFor(InstrumentRef instrument) => benchmark;

    public InstrumentRef? ForMarket => benchmark;
}
