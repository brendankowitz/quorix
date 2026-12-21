// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>Where a feedback report is in its life. Persisted as small integers; never renumber.</summary>
public enum FeedbackStatus
{
    /// <summary>Received and not yet published as a public issue.</summary>
    New = 1,

    /// <summary>Published as a public issue; the report carries its number and URL.</summary>
    Synced = 2,

    /// <summary>Closed by the maintainers.</summary>
    Closed = 3,
}
