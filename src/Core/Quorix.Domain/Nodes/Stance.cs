// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Nodes;

/// <summary>Whether a critique challenges or supports its target. Persisted as small integers; never renumber.</summary>
public enum Stance
{
    Challenges = 1,
    Supports = 2,
}
