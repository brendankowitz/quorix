// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.FinancialSkills.Importer.Publishing;

/// <summary>What a run did with one planned write.</summary>
public enum ItemOutcome
{
    /// <summary>Quorix accepted it on this run (including a replay of an earlier attempt whose answer was lost).</summary>
    Created = 1,

    /// <summary>Already on Quorix from an earlier run; nothing was sent.</summary>
    Skipped = 2,

    /// <summary>Not possible yet; a later run tries again.</summary>
    Deferred = 3,

    /// <summary>Cannot be imported as the journal and options stand; nothing was sent.</summary>
    Invalid = 4,

    /// <summary>Sent and refused, or the request failed; the message says why.</summary>
    Failed = 5,
}
