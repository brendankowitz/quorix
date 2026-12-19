// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>The outcome of a versioned update to a maintained aggregate (a projection).</summary>
public enum AggregateWrite
{
    /// <summary>The update changed the aggregate.</summary>
    Applied = 1,

    /// <summary>The aggregate already held the update; nothing was written.</summary>
    Unchanged = 2,

    /// <summary>
    /// A newer decision is already applied (a later visibility generation, or the same generation decided the other
    /// way); the stale part was refused. The caller reads the inputs again and sends a newer decision.
    /// </summary>
    Stale = 3,

    /// <summary>The update names the same item with different immutable details: the stored data disagrees with itself.</summary>
    Inconsistent = 4,
}
