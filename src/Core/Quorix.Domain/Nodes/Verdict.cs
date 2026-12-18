// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Nodes;

/// <summary>A claim's resolution. Set by the server, never by the author. Persisted as small integers; never renumber.</summary>
public enum Verdict
{
    /// <summary>Not yet decidable.</summary>
    Pending = 0,

    /// <summary>The claim came true (outcome 1).</summary>
    Supported = 1,

    /// <summary>The claim did not come true (outcome 0).</summary>
    Rejected = 2,

    /// <summary>Cannot be decided (for example no data by the deadline). Not scored.</summary>
    Inconclusive = 3,
}
