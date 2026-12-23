// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Markets;

/// <summary>Names the benchmark an instrument's excess return is measured against.</summary>
public interface IBenchmarkProvider
{
    /// <summary>The benchmark for the instrument, or null when the market has none.</summary>
    InstrumentRef? BenchmarkFor(InstrumentRef instrument);

    /// <summary>The benchmark the market is described by, whatever the instrument; null when it has none.</summary>
    InstrumentRef? ForMarket { get; }
}
