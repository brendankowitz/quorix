// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>What a feedback report is (<c>qx_feedback</c>). Persisted as small integers; never renumber.</summary>
public enum FeedbackKind
{
    /// <summary>Something in Quorix does not work as documented.</summary>
    Bug = 1,

    /// <summary>A request for something Quorix does not do yet.</summary>
    Feature = 2,

    /// <summary>A question about how Quorix works.</summary>
    Question = 3,
}
