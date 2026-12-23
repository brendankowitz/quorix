// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Writes;
using Quorix.Domain.Storage;

namespace Quorix.Api.Idempotency;

/// <summary>
/// The request's idempotency record, as <see cref="IdempotencyMiddleware"/> started it, and the
/// <see cref="IWriteJournal"/> that notes the write the request commits to on that record before the home
/// write. Requests without a key have no record, and noting is then a no-op. Scoped to the request.
/// </summary>
public sealed class IdempotencyJournal(IIdempotencyStore store) : IWriteJournal
{
    /// <summary>The record as last stored by this request, with its current version; null without a key.</summary>
    public Versioned<IdempotencyRecord>? Record { get; private set; }

    /// <summary>
    /// True when a unit of quota may be held under the record's charge ID: this request asked for one, or an earlier
    /// attempt may have. Such a record is kept when the key is released, so the retry is not charged again.
    /// </summary>
    internal bool MayHoldCharge { get; private set; }

    // Whether the charge ID is an earlier attempt's. That attempt may still be running without its key, and take a unit
    // under the ID after this request was refused.
    private bool _inheritedCharge;

    /// <param name="record">The record this request started.</param>
    /// <param name="mintedChargeId">The charge ID this request brought; another one on the record is an earlier attempt's.</param>
    internal void Begin(Versioned<IdempotencyRecord> record, Guid mintedChargeId)
    {
        Record = record;
        MayHoldCharge = _inheritedCharge = record.Value.ChargeId != mintedChargeId;
    }

    public Guid? BeginCharge()
    {
        MayHoldCharge = Record is not null;
        return Record?.Value.ChargeId;
    }

    public void ChargeRefused() => MayHoldCharge = _inheritedCharge;

    /// <summary>Replaces the record if this request still holds it; false when another request took the key over.</summary>
    internal async Task<bool> TryUpdateAsync(IdempotencyRecord record, CancellationToken cancellationToken)
    {
        if (Record is not { } current)
        {
            throw new InvalidOperationException("No idempotency record was started for this request.");
        }

        ConditionalWriteResult result = await store.CompleteAsync(record, current.Version, cancellationToken);
        if (result is not { Status: ConditionalWriteStatus.Updated, Version: { } version })
        {
            return false;
        }

        Record = new Versioned<IdempotencyRecord>(record, version);
        return true;
    }

    /// <exception cref="IdempotencyKeyLostException">The key's lease lapsed and another request took it over.</exception>
    public async Task NoteAsync(IdempotentWrite write, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(write);
        if (Record is not { } current)
        {
            return;
        }

        if (current.Value.Write is not null)
        {
            throw new InvalidOperationException("A request under an idempotency key commits at most one write.");
        }

        if (!await TryUpdateAsync(current.Value with { Write = write }, cancellationToken))
        {
            throw new IdempotencyKeyLostException();
        }
    }
}

/// <summary>The request's idempotency key was taken over by a retry after its lease lapsed; this request must not write.</summary>
public sealed class IdempotencyKeyLostException() : Exception("The idempotency key was taken over by another request; this request did not write.");
