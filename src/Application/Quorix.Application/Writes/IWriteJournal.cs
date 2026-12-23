// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.Application.Writes;

/// <summary>
/// Where a request notes the write it commits to, before the accepted message is enqueued and before the
/// home write. The API notes it on the request's idempotency record, so a retry under the same key resumes
/// this write rather than minting a duplicate. A failure to note it must throw: the write then never starts.
/// It also gives the ID the request's quota charge is made under, the same for every attempt under the key, so
/// that together they cost one unit.
/// </summary>
public interface IWriteJournal
{
    Task NoteAsync(IdempotentWrite write, CancellationToken cancellationToken);

    /// <summary>
    /// Called just before the request is charged: the ID to charge under, or null when nothing can retry the
    /// request, which is then charged each time. From here on the request may hold a unit, so its record is kept for a retry.
    /// </summary>
    Guid? BeginCharge();

    /// <summary>Called when the charge was refused: this request holds no unit under the ID, though an earlier attempt still may.</summary>
    void ChargeRefused();
}

/// <summary>The journal of a request made without an idempotency key, and of workers: nothing to note.</summary>
public sealed class NoWriteJournal : IWriteJournal
{
    public Task NoteAsync(IdempotentWrite write, CancellationToken cancellationToken) => Task.CompletedTask;

    public Guid? BeginCharge() => null;

    public void ChargeRefused()
    {
    }
}
