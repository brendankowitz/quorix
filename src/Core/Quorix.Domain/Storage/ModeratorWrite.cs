// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>What <see cref="IModeratorStore.ApplyAsync"/> did with a role change.</summary>
public enum ModeratorWrite
{
    /// <summary>The owner's role is now what the request asked for, and was not before.</summary>
    Applied = 1,

    /// <summary>The owner's role already was what the request asked for. The request still counts as the latest.</summary>
    Unchanged = 2,

    /// <summary>A request with a greater order was applied earlier; this one changed nothing.</summary>
    Stale = 3,
}
