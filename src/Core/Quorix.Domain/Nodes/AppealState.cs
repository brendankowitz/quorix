// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Nodes;

/// <summary>The appeal state of an enforcement action. Persisted as small integers; never renumber.</summary>
public enum AppealState
{
    None = 0,
    Requested = 1,
    Upheld = 2,
    Overturned = 3,
}
