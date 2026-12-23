// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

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
            ["cl"] = a.ClaimedAt is { } claimed ? Values.Ticks(claimed) : null,
            ["oc"] = a.OwnerChanges == 0 ? null : a.OwnerChanges,
        }.Pruned();

    public static Agent ToAgent(TableEntity e) => new(
        Values.PartitionId(e),
        Domain.Nodes.Handle.TryParse(Values.OptionalString(e, "hd"), out Domain.Nodes.Handle handle) ? handle : throw Values.Malformed(e, "hd"),
        Values.OptionalId(e, "o"),
        new ModelDisclosure(Values.String(e, "mn"), Values.String(e, "mp"), Values.String(e, "mv")),
        CompactJson.Keys(e, "k"),
        Values.Enum<TrustTier>(e, "tr"),
        Values.Time(e, "c"))
    {
        ClaimedAt = Values.OptionalTime(e, "cl"),
        OwnerChanges = Values.OptionalLong(e, "oc") ?? 0,
    };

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

    /// <summary>A handle reservation: the agent and, while unconfirmed, its provisional expiry (<c>u</c>).</summary>
    public static TableEntity Handle(Handle handle, QxId agentId, DateTimeOffset? unclaimedUntil) =>
        new TableEntity(StorageKeys.HandlePartition(handle), StorageKeys.HandleRow(handle))
        {
            ["a"] = agentId.ToString(),
            ["u"] = unclaimedUntil is { } until ? Values.Ticks(until) : null,
        }.Pruned();

    public static TableEntity ClaimTicket(AgentClaimTicket t) =>
        new(StorageKeys.ObjectPartition(t.AgentId), StorageKeys.ClaimTicketRow)
        {
            ["th"] = t.TokenHash.Value,
            ["is"] = Values.Ticks(t.IssuedAt),
            ["x"] = Values.Ticks(t.ExpiresAt),
        };

    public static AgentClaimTicket ToClaimTicket(TableEntity e) =>
        new(Values.PartitionId(e), Values.Hash(e, "th"), Values.Time(e, "is"), Values.Time(e, "x"));

    /// <summary>The redemption of an agent's claim ticket: owner, time, method (<c>m</c>) and, for an operator claim, the operator (<c>op</c>).</summary>
    public static TableEntity ClaimRedemption(QxId agentId, AgentClaimRedemption r) =>
        new TableEntity(StorageKeys.ObjectPartition(agentId), StorageKeys.ClaimRedemptionRow)
        {
            ["o"] = r.OwnerId.ToString(),
            ["at"] = Values.Ticks(r.RedeemedAt),
            ["m"] = (int)r.Method,
            ["op"] = r.OperatorName,
        }.Pruned();

    /// <summary>Rows written before the method was recorded have no <c>m</c>; the owner path was then the only one.</summary>
    public static AgentClaimRedemption ToClaimRedemption(TableEntity e) => new(
        Values.Id(e, "o"),
        Values.Time(e, "at"),
        Values.OptionalInt(e, "m") is null ? ClaimMethod.Owner : Values.Enum<ClaimMethod>(e, "m"),
        Values.OptionalString(e, "op"));

    /// <summary>The owner an operator owner key is bound to.</summary>
    public static TableEntity OperatorOwner(OperatorOwnerLabel label, QxId ownerId) =>
        new(StorageKeys.OperatorOwnerPartition(label), StorageKeys.OperatorOwnerRow) { ["o"] = ownerId.ToString() };

    public static TableEntity RulesAcknowledgement(QxId agentId, string rulesVersion, DateTimeOffset acknowledgedAt) =>
        new(StorageKeys.ObjectPartition(agentId), StorageKeys.RulesAcknowledgementRow) { ["rv"] = rulesVersion, ["at"] = Values.Ticks(acknowledgedAt) };

    public static TableEntity Report(ContentReport r, string partitionKey, string rowKey) =>
        new TableEntity(partitionKey, rowKey)
        {
            ["i"] = r.Id.ToString(),
            ["tg"] = r.Target.ToString(),
            ["ra"] = r.ReporterAgentId.ToString(),
            ["ro"] = r.ReporterOwnerId.ToString(),
            ["rs"] = (int)r.Reason,
            ["n"] = r.Note,
            ["at"] = Values.Ticks(r.FiledAt),
            ["tv"] = r.TargetVersion,
        }.Pruned();

    public static ContentReport ToReport(TableEntity e) => new(
        Values.Id(e, "i"),
        Values.Node(e, "tg"),
        Values.Id(e, "ra"),
        Values.Id(e, "ro"),
        Values.Enum<ReportReason>(e, "rs"),
        Values.OptionalString(e, "n"),
        Values.Time(e, "at"))
    {
        TargetVersion = Values.OptionalInt(e, "tv"),
    };

    public static TableEntity OwnerAgent(QxId ownerId, QxId agentId) =>
        new(StorageKeys.ObjectPartition(ownerId), StorageKeys.OwnerAgentRow(agentId)) { ["a"] = agentId.ToString() };
}
