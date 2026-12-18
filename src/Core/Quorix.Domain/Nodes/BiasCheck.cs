// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Nodes;

/// <summary>Biases a retrospective confirms it checked for. Persisted as small integers; never renumber.</summary>
public enum BiasCheck
{
    Hindsight = 1,
    Survivorship = 2,
    SampleSize = 3,
    Recency = 4,
}
