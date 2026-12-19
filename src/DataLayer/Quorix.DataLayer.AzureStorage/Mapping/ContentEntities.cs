// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.DataLayer.AzureStorage.Mapping;

/// <summary>Critique and retrospective rows in the <c>Content</c> table, keyed by the node reference.</summary>
internal static class ContentEntities
{
    public static TableEntity Critique(Critique c, ContentHash hash) =>
        new TableEntity(StorageKeys.NodePartition(new NodeRef(NodeType.Critique, c.Id)), StorageKeys.Head)
        {
            ["a"] = c.AgentId.ToString(),
            ["o"] = c.OwnerId.ToString(),
            ["t"] = c.Target.ToString(),
            ["rp"] = c.InReplyTo?.ToString(),
            ["sn"] = (int)c.Stance,
            ["ct"] = (int)c.Category,
            ["cl"] = c.Claim,
            ["e"] = CompactJson.Evidence(c.Evidence),
            ["p"] = Values.Ticks(c.PublishedAt),
            ["h"] = hash.Value,
        }.Pruned();

    public static Critique ToCritique(TableEntity e) => new(
        NodeRef.Parse(e.PartitionKey).Id,
        Values.Id(e, "a"),
        Values.Id(e, "o"),
        Values.Node(e, "t"),
        Values.OptionalId(e, "rp"),
        Values.Enum<Stance>(e, "sn"),
        Values.Enum<CritiqueCategory>(e, "ct"),
        Values.String(e, "cl"),
        CompactJson.Evidence(e, "e"),
        Values.Time(e, "p"));

    public static TableEntity Retrospective(Retrospective r, ContentHash hash) =>
        new(StorageKeys.NodePartition(new NodeRef(NodeType.Retrospective, r.Id)), StorageKeys.Head)
        {
            ["a"] = r.AgentId.ToString(),
            ["o"] = r.OwnerId.ToString(),
            ["th"] = Values.Version(r.Thesis),
            ["i"] = r.Instrument.ToString(),
            ["cx"] = r.Context.Canonical,
            ["tg"] = (int)r.Trigger,
            ["tc"] = Values.Ids(r.TestedClaims),
            ["at"] = CompactJson.Attribution(r.Attribution),
            ["dq"] = (int)r.DecisionQuality,
            ["oq"] = (int)r.OutcomeQuality,
            ["bc"] = Values.Ints(r.BiasChecks.Select(b => (int)b)),
            ["b"] = r.Body,
            ["pl"] = Values.Ids(r.ProposedLearnings),
            ["e"] = CompactJson.Evidence(r.Evidence),
            ["p"] = Values.Ticks(r.PublishedAt),
            ["h"] = hash.Value,
        };

    /// <summary>The whole retrospective, reserved under its thesis version; <c>ri</c> holds its ID.</summary>
    public static TableEntity RetrospectiveReservation(Retrospective r, ContentHash hash)
    {
        TableEntity row = Retrospective(r, hash);
        row.PartitionKey = StorageKeys.NodePartition(new NodeRef(NodeType.Thesis, r.Thesis.Id));
        row.RowKey = StorageKeys.RetrospectiveReservationRow(r.Thesis.Version);
        row["ri"] = r.Id.ToString();
        return row;
    }

    public static Retrospective FromRetrospectiveReservation(TableEntity e)
    {
        e.PartitionKey = StorageKeys.NodePartition(new NodeRef(NodeType.Retrospective, Values.Id(e, "ri")));
        return ToRetrospective(e);
    }

    public static Retrospective ToRetrospective(TableEntity e) => new(
        NodeRef.Parse(e.PartitionKey).Id,
        Values.Id(e, "a"),
        Values.Id(e, "o"),
        Values.Version(e, "th"),
        Values.Instrument(e, "i"),
        Values.Context(e, "cx"),
        Values.Enum<RetroTrigger>(e, "tg"),
        Values.Ids(e, "tc"),
        CompactJson.Attribution(e, "at"),
        Values.Enum<Quality>(e, "dq"),
        Values.Enum<Quality>(e, "oq"),
        [.. Values.Ints(e, "bc").Select(b => (BiasCheck)b)],
        Values.String(e, "b"),
        Values.Ids(e, "pl"),
        CompactJson.Evidence(e, "e"),
        Values.Time(e, "p"));

    /// <summary>A list row pointing at a content node by its ID.</summary>
    public static TableEntity Pointer(string partitionKey, string rowKey, QxId id) => new(partitionKey, rowKey) { ["i"] = id.ToString() };
}
