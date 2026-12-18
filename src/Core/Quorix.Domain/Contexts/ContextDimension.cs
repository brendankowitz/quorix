// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Contexts;

/// <summary>The seven fixed context dimensions. Persisted as small integers; never renumber.</summary>
public enum ContextDimension
{
    Market = 1,
    AssetClass = 2,
    Sector = 3,
    StrategyKind = 4,
    Regime = 5,
    Situation = 6,
    Horizon = 7,
}
