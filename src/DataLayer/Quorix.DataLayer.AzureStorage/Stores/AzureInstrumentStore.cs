// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="IInstrumentStore"/> over the <c>Instruments</c> table. The listing row (partition market, row symbol,
/// insert-if-absent) is the one commit point. The pointer row from the node ID is written before it, so every listing
/// can be found by its ID; a crash or a lost race between the two leaves only a pointer whose ID the listing under that
/// key does not carry, which <see cref="GetByIdAsync"/> answers as absent. Nothing needs repair or a rebuild.
/// </summary>
public sealed class AzureInstrumentStore(StorageTables tables) : IInstrumentStore
{
    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<ProposedInstrument> AddAsync(ProposedInstrument instrument, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        await _tables.Instruments.UpsertEntityAsync(InstrumentEntities.Pointer(instrument), TableUpdateMode.Replace, cancellationToken);
        return await _tables.Instruments.TryAddAsync(InstrumentEntities.Listing(instrument), cancellationToken) is not null
            ? instrument
            : await GetAsync(instrument.Ref, cancellationToken)
                ?? throw new InvalidOperationException($"{instrument.Ref} reported as listed but cannot be read.");
    }

    public async Task<ProposedInstrument?> GetAsync(InstrumentRef instrument, CancellationToken cancellationToken) =>
        await _tables.Instruments.GetAsync(instrument.Market, StorageKeys.InstrumentRow(instrument.Symbol), cancellationToken) is { } row
            ? InstrumentEntities.ToListing(row)
            : null;

    public async Task<ProposedInstrument?> GetByIdAsync(QxId id, CancellationToken cancellationToken) =>
        await GetByProposalAsync(id, cancellationToken) is { } listing && listing.Id == id ? listing : null;

    public async Task<ProposedInstrument?> GetByProposalAsync(QxId id, CancellationToken cancellationToken) =>
        await _tables.Instruments.GetAsync(StorageKeys.NodePartition(new NodeRef(NodeType.Instrument, id)), StorageKeys.Head, cancellationToken) is { } pointer
            ? await GetAsync(Values.Instrument(pointer, "in"), cancellationToken)
            : null;

    public async Task<IReadOnlyList<ProposedInstrument>> ListAsync(string market, string? afterSymbol, int limit, CancellationToken cancellationToken)
    {
        OrderKeys.Market(market);

        // Rows are read strictly after the symbol: the next possible key is the symbol with the lowest character added.
        string from = afterSymbol is null ? string.Empty : StorageKeys.InstrumentRow(afterSymbol) + " ";
        List<TableEntity> rows = await _tables.Instruments.TakeRangeAsync(market, from, "~", limit, cancellationToken);
        return [.. rows.Select(InstrumentEntities.ToListing)];
    }

    public async Task<IReadOnlyList<ProposedInstrument>> ListAllAsync(CancellationToken cancellationToken)
    {
        // A listing's partition is its market, in digits and capitals; a pointer's is a node ID, which starts with a small letter.
        List<ProposedInstrument> listings = [];
        await foreach (TableEntity row in _tables.Instruments.QueryAsync<TableEntity>(TableClient.CreateQueryFilter($"PartitionKey lt {"a"}"), cancellationToken: cancellationToken))
        {
            listings.Add(InstrumentEntities.ToListing(row));
        }

        return listings;
    }
}
