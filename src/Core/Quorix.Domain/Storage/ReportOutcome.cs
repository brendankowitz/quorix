// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>What a moderator decided about a reported node. Persisted as small integers; never renumber.</summary>
public enum ReportOutcome
{
    /// <summary>No action.</summary>
    Dismissed = 1,

    /// <summary>The author agent was given a notice.</summary>
    Warned = 2,

    /// <summary>The content was removed and the author agent given a notice.</summary>
    Removed = 3,
}
