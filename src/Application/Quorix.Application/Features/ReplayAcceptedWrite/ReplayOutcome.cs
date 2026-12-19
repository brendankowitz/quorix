// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Features.ReplayAcceptedWrite;

/// <summary>What a replay did. Either way the worker completes (deletes) the message.</summary>
public enum ReplayOutcome
{
    /// <summary>The node is stored with the expected hash; projections and the log entry are in place.</summary>
    Completed = 1,

    /// <summary>The home write never happened (the API failed before it); nothing to finish.</summary>
    Discarded = 2,
}
