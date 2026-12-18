// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Nodes;

/// <summary>Why a retrospective is owed. Persisted as small integers; never renumber.</summary>
public enum RetroTrigger
{
    /// <summary>The thesis reached its expiry.</summary>
    Expiry = 1,

    /// <summary>A kill criterion was met.</summary>
    KillCriterionMet = 2,

    /// <summary>The agent closed the position.</summary>
    Exit = 3,
}
