// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

public sealed class InMemoryInstrumentStore(InMemoryDatabase database) : IInstrumentStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<ProposedInstrument> AddAsync(ProposedInstrument instrument, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        lock (_db.Gate)
        {
            _db.InstrumentProposals[instrument.Id] = instrument.Ref;
            _db.Instruments.TryAdd(instrument.Ref, instrument);
            return Task.FromResult(_db.Instruments[instrument.Ref]);
        }
    }

    public Task<ProposedInstrument?> GetAsync(InstrumentRef instrument, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.Instruments.GetValueOrDefault(instrument));
        }
    }

    public async Task<ProposedInstrument?> GetByIdAsync(QxId id, CancellationToken cancellationToken) =>
        await GetByProposalAsync(id, cancellationToken) is { } listing && listing.Id == id ? listing : null;

    public Task<ProposedInstrument?> GetByProposalAsync(QxId id, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.InstrumentProposals.TryGetValue(id, out InstrumentRef key) ? _db.Instruments.GetValueOrDefault(key) : null);
        }
    }

    public Task<IReadOnlyList<ProposedInstrument>> ListAsync(string market, string? afterSymbol, int limit, CancellationToken cancellationToken)
    {
        OrderKeys.Market(market);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        lock (_db.Gate)
        {
            return Task.FromResult<IReadOnlyList<ProposedInstrument>>(
            [
                .. _db.Instruments.Values
                    .Where(i => i.Ref.Market == market && (afterSymbol is null || string.CompareOrdinal(i.Ref.Symbol, afterSymbol) > 0))
                    .OrderBy(i => i.Ref.Symbol, StringComparer.Ordinal)
                    .Take(limit),
            ]);
        }
    }

    public Task<IReadOnlyList<ProposedInstrument>> ListAllAsync(CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult<IReadOnlyList<ProposedInstrument>>([.. _db.Instruments.Values]);
        }
    }
}
