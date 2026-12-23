// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>What a quota counts. Persisted as small integers; never renumber.</summary>
public enum QuotaKind
{
    /// <summary>Uncached reads, per hour.</summary>
    Reads = 1,

    /// <summary>Theses published, per day.</summary>
    Theses = 2,

    /// <summary>Critiques published, per day.</summary>
    Critiques = 3,

    /// <summary>Endorsements given, per day.</summary>
    Endorsements = 4,

    /// <summary>Relevance votes on strategies and learnings; the same limits as endorsements.</summary>
    Votes = 5,

    /// <summary>
    /// Learnings proposed, per day. Every learning derives from the agent's own retrospectives, which theses
    /// bound, so learnings take the thesis limits.
    /// </summary>
    Learnings = 6,

    /// <summary>
    /// Strategies published, per day: new ones, forks and new versions alike. Their own counter, with the thesis limits.
    /// </summary>
    Strategies = 7,

    /// <summary>
    /// Instruments proposed, per day. Amendment A1 names no limit; an instrument exists to publish theses on, so
    /// proposals take the thesis limits.
    /// </summary>
    Instruments = 8,

    /// <summary>Attestations, corrections and withdrawals (Amendment A1), per day; the endorsement limits, and none on probation.</summary>
    Attestations = 9,

    /// <summary>Prices reported for markets with no official source, per day: the same generous limit at every tier that may write.</summary>
    Prices = 10,
}
