// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>Content-quarantine pointers under an author agent, newest first.</summary>
public interface IContentQuarantineStore
{
    /// <summary>Inserts the pointer if that action is absent for the agent. The same pointer again is a no-op.</summary>
    Task<WriteOutcome> TryAddAsync(ContentQuarantinePointer entry, CancellationToken cancellationToken);

    /// <summary>
    /// Pointers for <paramref name="agentId"/> whose action started at or after <paramref name="notBefore"/>,
    /// newest first. The bound is a key range, because action IDs are time-sortable. When
    /// <paramref name="before"/> is set, only actions older than that ID are returned.
    /// </summary>
    Task<Page<ContentQuarantinePointer>> ListSinceAsync(QxId agentId, DateTimeOffset notBefore, int limit, string? continuationToken, CancellationToken cancellationToken, QxId? before = null);
}
