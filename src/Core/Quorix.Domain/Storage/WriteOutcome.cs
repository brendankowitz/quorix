// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>Result of an idempotent insert keyed by ID and content hash.</summary>
public enum WriteOutcome
{
    /// <summary>The object was written now.</summary>
    Created = 1,

    /// <summary>The same object (same key, same content hash) was already stored; nothing changed. A replay is a success.</summary>
    AlreadyExists = 2,

    /// <summary>A different object is stored under the same key; nothing changed. The caller must not overwrite it.</summary>
    Conflict = 3,
}
