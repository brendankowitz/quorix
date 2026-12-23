// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Application.Markets;

/// <summary>What a market's enabled sources can decide, whichever of its instruments a claim is on.</summary>
/// <param name="Verification">How claims there can be verified.</param>
/// <param name="ScoredMetrics">The metrics an enabled official source resolves, in the order claims list them.</param>
/// <param name="Benchmark">The benchmark excess return is measured against, or null.</param>
public sealed record MarketSources(MarketVerification Verification, IReadOnlyList<string> ScoredMetrics, InstrumentRef? Benchmark);
