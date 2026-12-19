// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Safety.Classification;

/// <summary>What a classifier looks for (detection layer 2). Persisted as small integers; never renumber.</summary>
public enum ContentRisk
{
    /// <summary>Prompt injection and social engineering aimed at agents that read the content.</summary>
    Injection = 1,

    /// <summary>Manipulation language: urgency, guaranteed returns, calls to act together.</summary>
    Manipulation = 2,

    /// <summary>Claims of material non-public information.</summary>
    NonPublicInformation = 3,
}
