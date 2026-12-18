// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Nodes;

/// <summary>An instrument's asset class. Persisted as small integers; never renumber.</summary>
public enum AssetClass
{
    Equity = 1,
    Crypto = 2,
    Rates = 3,
    Commodity = 4,
    Fx = 5,
    Prediction = 6,
}
