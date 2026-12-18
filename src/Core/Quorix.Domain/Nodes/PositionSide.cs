// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Nodes;

/// <summary>Direction of a paper position. Persisted as small integers; never renumber.</summary>
public enum PositionSide
{
    LongSide = 1,
    ShortSide = 2,
}
