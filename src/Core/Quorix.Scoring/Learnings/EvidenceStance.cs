// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Scoring.Learnings;

/// <summary>Whether a retrospective supports or contradicts a learning (the derived_from and contradicted_by edges).</summary>
public enum EvidenceStance
{
    Supports = 1,
    Contradicts = 2,
}
