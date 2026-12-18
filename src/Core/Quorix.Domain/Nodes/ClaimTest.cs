// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Nodes;

/// <summary>How a metric claim is judged against a series of closes. Persisted as small integers; never renumber.</summary>
public enum ClaimTest
{
    /// <summary>Supported if any close on or before the deadline meets the condition.</summary>
    Touch = 1,

    /// <summary>Judged on the last close on or before the deadline.</summary>
    At = 2,
}
