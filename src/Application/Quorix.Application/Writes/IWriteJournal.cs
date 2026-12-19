// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.Application.Writes;

/// <summary>
/// Where a request notes the write it commits to, before the accepted message is enqueued and before the
/// home write. The API notes it on the request's idempotency record, so a retry under the same key resumes
/// this write rather than minting a duplicate. A failure to note it must throw: the write then never starts.
/// </summary>
public interface IWriteJournal
{
    Task NoteAsync(IdempotentWrite write, CancellationToken cancellationToken);
}

/// <summary>The journal of a request made without an idempotency key, and of workers: nothing to note.</summary>
public sealed class NoWriteJournal : IWriteJournal
{
    public Task NoteAsync(IdempotentWrite write, CancellationToken cancellationToken) => Task.CompletedTask;
}
