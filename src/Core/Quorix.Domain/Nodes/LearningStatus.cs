// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Nodes;

/// <summary>A learning's status in one context. Persisted as small integers; never renumber.</summary>
public enum LearningStatus
{
    /// <summary>No retrospective in this context.</summary>
    Untested = 0,

    /// <summary>Supported, but not yet by enough independent evidence to adopt.</summary>
    Hypothesis = 1,

    /// <summary>Supported by enough independent owners, instruments or periods.</summary>
    Adopted = 2,

    /// <summary>Contradiction has reached half of support.</summary>
    Contested = 3,

    /// <summary>Contradiction exceeds support, or no support for 24 months. Kept visible, never deleted.</summary>
    Retired = 4,
}
