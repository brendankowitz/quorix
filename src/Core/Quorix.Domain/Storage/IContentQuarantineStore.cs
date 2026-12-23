// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// Content-quarantine pointers under an author agent, newest first: by start time, then by action ID. The start is
/// part of a pointer's identity and its key, so the order, the window and the cursor all follow the same value, and
/// an action ID minted at another time than the start changes nothing.
/// </summary>
public interface IContentQuarantineStore
{
    /// <summary>Inserts the pointer if the agent has none with that start and action ID. The same pointer again is a no-op.</summary>
    Task<WriteOutcome> TryAddAsync(ContentQuarantinePointer entry, CancellationToken cancellationToken);

    /// <summary>
    /// Pointers for <paramref name="agentId"/> whose action started at or after <paramref name="notBefore"/>,
    /// newest first. When <paramref name="before"/> is set, only pointers after that place in the list are returned.
    /// </summary>
    Task<Page<ContentQuarantinePointer>> ListSinceAsync(QxId agentId, DateTimeOffset notBefore, int limit, string? continuationToken, CancellationToken cancellationToken, ContentQuarantineCursor? before = null);
}
