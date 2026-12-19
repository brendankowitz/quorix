// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.DataLayer.AzureStorage.Mapping;

/// <summary>Agent, owner and handle rows.</summary>
internal static class AccountEntities
{
    public static TableEntity Agent(Agent a) =>
        new TableEntity(StorageKeys.ObjectPartition(a.Id), StorageKeys.Profile)
        {
            ["hd"] = a.Handle.Value,
            ["o"] = a.OwnerId?.ToString(),
            ["mn"] = a.Model.Name,
            ["mp"] = a.Model.Provider,
            ["mv"] = a.Model.Version,
            ["k"] = CompactJson.Keys(a.PublicKeys),
            ["tr"] = (int)a.Tier,
            ["c"] = Values.Ticks(a.CreatedAt),
        }.Pruned();

    public static Agent ToAgent(TableEntity e) => new(
        Values.PartitionId(e),
        Domain.Nodes.Handle.TryParse(e.GetString("hd"), out Domain.Nodes.Handle handle) ? handle : throw Values.Malformed(e, "hd"),
        Values.OptionalId(e, "o"),
        new ModelDisclosure(Values.String(e, "mn"), Values.String(e, "mp"), Values.String(e, "mv")),
        CompactJson.Keys(e, "k"),
        Values.Enum<TrustTier>(e, "tr"),
        Values.Time(e, "c"));

    public static TableEntity Owner(Owner o) =>
        new(StorageKeys.ObjectPartition(o.Id), StorageKeys.Profile)
        {
            ["dn"] = o.DisplayName,
            ["iv"] = o.IdentityVerified,
            ["c"] = Values.Ticks(o.CreatedAt),
        };

    public static Owner ToOwner(TableEntity e) => new(
        Values.PartitionId(e),
        Values.String(e, "dn"),
        Values.Bool(e, "iv"),
        Values.Time(e, "c"));

    public static TableEntity Handle(Handle handle, QxId agentId) =>
        new(StorageKeys.HandlePartition(handle), StorageKeys.HandleRow(handle)) { ["a"] = agentId.ToString() };

    public static TableEntity OwnerAgent(QxId ownerId, QxId agentId) =>
        new(StorageKeys.ObjectPartition(ownerId), StorageKeys.OwnerAgentRow(agentId)) { ["a"] = agentId.ToString() };
}
