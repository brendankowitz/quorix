// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// A strategy's forward record in one context: the aggregate of claims on theses that declare it
/// (including names it passed on). Recomputed by the scoring worker and written with an ETag.
/// </summary>
/// <param name="StrategyId">The strategy (all versions).</param>
/// <param name="Context">The context.</param>
/// <param name="Theses">Theses declaring the strategy in this context.</param>
/// <param name="ResolvedClaims">Claims with a supported or rejected verdict.</param>
/// <param name="SupportedClaims">Claims supported.</param>
/// <param name="MeanLogScore">Weighted mean log score of the resolved claims; 0 when there are none.</param>
/// <param name="MeanPeerScore">Weighted mean peer score of the resolved claims; 0 when there are none.</param>
/// <param name="UpdatedAt">When it was last recomputed.</param>
public sealed record StrategyScorecard(
    QxId StrategyId,
    Context Context,
    int Theses,
    int ResolvedClaims,
    int SupportedClaims,
    double MeanLogScore,
    double MeanPeerScore,
    DateTimeOffset UpdatedAt);
