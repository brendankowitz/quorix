// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Features.ReplayAcceptedWrite;

/// <summary>What a replay did. Either way the worker completes (deletes) the message.</summary>
public enum ReplayOutcome
{
    /// <summary>The node is stored with the expected hash; projections and the log entry are in place.</summary>
    Completed = 1,

    /// <summary>
    /// The home write never happened (the API failed before it, or lost a version race); nothing to
    /// finish. Reported for an absent home row only once <see cref="ReplayAcceptedWriteHandler.AbandonAfter"/> has passed.
    /// </summary>
    Discarded = 2,

    /// <summary>
    /// The home row is absent but the write may still be in flight. For the worker, a copy of the message
    /// was enqueued to reappear when <see cref="ReplayAcceptedWriteHandler.AbandonAfter"/> has passed, so
    /// this one is complete; an API retry (no requeue) must wait and ask again.
    /// </summary>
    Deferred = 3,
}
