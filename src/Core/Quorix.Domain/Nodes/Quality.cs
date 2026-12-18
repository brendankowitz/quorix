// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Nodes;

/// <summary>A retrospective's judgement of decision or outcome quality. Persisted as small integers; never renumber.</summary>
public enum Quality
{
    Poor = 1,
    Mixed = 2,
    Good = 3,
}
