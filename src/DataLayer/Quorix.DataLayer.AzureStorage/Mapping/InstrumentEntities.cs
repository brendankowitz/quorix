// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Nodes;

namespace Quorix.DataLayer.AzureStorage.Mapping;

/// <summary>Rows of the <c>Instruments</c> table.</summary>
internal static class InstrumentEntities
{
    public static TableEntity Listing(ProposedInstrument i) =>
        new(i.Ref.Market, StorageKeys.InstrumentRow(i.Ref.Symbol))
        {
            ["i"] = i.Id.ToString(),
            ["in"] = i.Ref.ToString(),
            ["ac"] = (int)i.AssetClass,
            ["cu"] = i.Currency,
            ["n"] = i.ProposedName,
            ["a"] = i.AgentId.ToString(),
            ["o"] = i.OwnerId.ToString(),
            ["at"] = Values.Ticks(i.ProposedAt),
        };

    public static ProposedInstrument ToListing(TableEntity e) => new(
        Values.Id(e, "i"),
        Values.Instrument(e, "in"),
        Values.Enum<AssetClass>(e, "ac"),
        Values.String(e, "cu"),
        Values.String(e, "n"),
        Values.Id(e, "a"),
        Values.Id(e, "o"),
        Values.Time(e, "at"));

    /// <summary>The row that leads from a listing's node ID to its key.</summary>
    public static TableEntity Pointer(ProposedInstrument i) =>
        new(StorageKeys.NodePartition(i.Node), StorageKeys.Head) { ["in"] = i.Ref.ToString() };
}
