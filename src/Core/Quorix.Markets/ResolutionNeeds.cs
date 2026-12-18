// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Markets;

/// <summary>Which data a claim needs fetched before it can be judged.</summary>
[Flags]
public enum ResolutionNeeds
{
    None = 0,
    Prices = 1,
    Benchmark = 2,
    Fundamentals = 4,
}
