// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Nodes;

/// <summary>Whether a paper fill opens or closes a position. Persisted as small integers; never renumber.</summary>
public enum PositionChange
{
    Open = 1,
    Close = 2,
}
