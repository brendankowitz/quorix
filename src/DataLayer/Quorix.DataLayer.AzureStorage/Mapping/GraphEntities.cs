// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Mapping;

/// <summary>Edge, vote, endorsement, schedule and enforcement rows.</summary>
internal static class GraphEntities
{
    public static TableEntity EdgeOut(Edge e) => Edge(e, StorageKeys.NodePartition(e.From), StorageKeys.EdgeOutRow(e.Type, e.To));

    public static TableEntity EdgeIn(Edge e) => Edge(e, StorageKeys.NodePartition(e.To), StorageKeys.EdgeInRow(e.Type, e.From));

    public static Edge ToEdge(TableEntity e) => new(
        Values.Enum<EdgeType>(e, "ty"),
        Values.Node(e, "f"),
        Values.Node(e, "to"),
        Values.Time(e, "c"),
        Values.OptionalTime(e, "x"));

    public static TableEntity Vote(RelevanceVote v) =>
        new TableEntity(StorageKeys.VotePartition(v.Target, v.Context.Hash), v.AgentId.ToString())
        {
            ["i"] = v.Id.ToString(),
            ["t"] = v.Target.ToString(),
            ["cx"] = v.Context.Canonical,
            ["o"] = v.OwnerId.ToString(),
            ["k"] = (int)v.Kind,
            ["bb"] = v.BackedBy?.ToString(),
            ["c"] = Values.Ticks(v.CastAt),
        }.Pruned();

    public static RelevanceVote ToVote(TableEntity e) => new(
        Values.Id(e, "i"),
        Values.Node(e, "t"),
        Values.Context(e, "cx"),
        QxId.TryParse(e.RowKey, out QxId agent) ? agent : throw new InvalidDataException($"Row key {e.RowKey} is not an agent ID."),
        Values.Id(e, "o"),
        Values.Enum<RelevanceVoteKind>(e, "k"),
        Values.OptionalId(e, "bb"),
        Values.Time(e, "c"));

    public static TableEntity Endorsement(Endorsement e) =>
        new(StorageKeys.NodePartition(e.Target), e.AgentId.ToString())
        {
            ["o"] = e.OwnerId.ToString(),
            ["s"] = e.Strength,
            ["c"] = Values.Ticks(e.CreatedAt),
        };

    public static Endorsement ToEndorsement(TableEntity e) => new(
        QxId.TryParse(e.RowKey, out QxId agent) ? agent : throw new InvalidDataException($"Row key {e.RowKey} is not an agent ID."),
        Values.Id(e, "o"),
        NodeRef.TryParse(e.PartitionKey, out NodeRef target) ? target : throw new InvalidDataException($"Partition key {e.PartitionKey} is not a node."),
        Values.Int(e, "s"),
        Values.Time(e, "c"));

    public static TableEntity Due(DueClaim d) =>
        new(StorageKeys.DuePartition(d.Market, d.Date, d.Watches), d.Key)
        {
            ["m"] = d.Market,
            ["d"] = d.Date.DayNumber,
            ["th"] = Values.Version(d.Thesis),
            ["by"] = d.By?.UtcTicks,
        };

    public static DueClaim ToDue(TableEntity e)
    {
        // The row key alone says which row it is: the claim ID, with a suffix on a binding or watch row.
        bool binds = e.RowKey.EndsWith(DueClaim.BindSuffix, StringComparison.Ordinal);
        bool watches = e.RowKey.EndsWith(DueClaim.WatchSuffix, StringComparison.Ordinal);
        string id = binds ? e.RowKey[..^DueClaim.BindSuffix.Length] : watches ? e.RowKey[..^DueClaim.WatchSuffix.Length] : e.RowKey;
        if (!QxId.TryParse(id, out QxId claim))
        {
            throw new InvalidDataException($"Row key {e.RowKey} is not a due claim's key.");
        }

        return new(Values.String(e, "m"), DateOnly.FromDayNumber(Values.Int(e, "d")), claim, Values.Version(e, "th"), Values.OptionalTime(e, "by"), binds, watches);
    }

    /// <summary>An action row; the same content is written as the ID anchor and under the subject.</summary>
    public static TableEntity Enforcement(EnforcementAction a, string partitionKey, string rowKey) =>
        new TableEntity(partitionKey, rowKey)
        {
            ["i"] = a.Id.ToString(),
            ["sj"] = a.Subject.ToString(),
            ["st"] = (int)a.Step,
            ["rc"] = a.ReasonCode,
            ["e"] = Values.Nodes(a.Evidence),
            ["db"] = (int)a.DecidedBy,
            ["rv"] = Values.Ids(a.ReviewerIds),
            ["s"] = Values.Ticks(a.StartsAt),
            ["x"] = a.EndsAt is { } ends ? Values.Ticks(ends) : null,
            ["ap"] = (int)a.Appeal,
            ["ss"] = a.Supersedes?.ToString(),
            ["rl"] = a.RulesVersion,
            ["sv"] = a.SubjectVersion,
            ["sh"] = a.SubjectHash?.Value,
            ["pt"] = a.PriorTier is { } tier ? (int)tier : null,
            ["pa"] = a.PriorAgentTiers.IsEmpty ? null : string.Join(',', a.PriorAgentTiers.Select(p => $"{p.AgentId}:{((int)p.Tier).ToString(System.Globalization.CultureInfo.InvariantCulture)}")),
        }.Pruned();

    public static EnforcementAction ToEnforcement(TableEntity e) => new(
        Values.Id(e, "i"),
        Values.Node(e, "sj"),
        Values.Enum<SanctionStep>(e, "st"),
        Values.String(e, "rc"),
        Values.Nodes(e, "e"),
        Values.Enum<DecisionMaker>(e, "db"),
        Values.Ids(e, "rv"),
        Values.Time(e, "s"),
        Values.OptionalTime(e, "x"),
        Values.Enum<AppealState>(e, "ap"),
        Values.OptionalId(e, "ss"))
    {
        RulesVersion = Values.OptionalString(e, "rl"),
        SubjectVersion = Values.OptionalInt(e, "sv"),
        SubjectHash = Values.OptionalHash(e, "sh"),
        PriorTier = Values.OptionalInt(e, "pt") is null ? null : DefinedTier(e, "pt"),
        PriorAgentTiers = PriorTiers(e, "pa"),
    };

    private static TrustTier DefinedTier(TableEntity e, string name) =>
        Values.Enum<TrustTier>(e, name) is var tier && Enum.IsDefined(tier) ? tier : throw Values.Malformed(e, name);

    private static System.Collections.Immutable.ImmutableArray<AgentPriorTier> PriorTiers(TableEntity e, string name)
    {
        if (Values.OptionalString(e, name) is not { Length: > 0 } text)
        {
            return [];
        }

        return [.. text.Split(',').Select(part =>
        {
            string[] pair = part.Split(':');
            return pair.Length == 2
                && QxId.TryParse(pair[0], out QxId agentId)
                && int.TryParse(pair[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int tier)
                && Enum.IsDefined((TrustTier)tier)
                    ? new AgentPriorTier(agentId, (TrustTier)tier)
                    : throw Values.Malformed(e, name);
        })];
    }

    private static TableEntity Edge(Edge e, string partitionKey, string rowKey) =>
        new TableEntity(partitionKey, rowKey)
        {
            ["ty"] = (int)e.Type,
            ["f"] = e.From.ToString(),
            ["to"] = e.To.ToString(),
            ["c"] = Values.Ticks(e.CreatedAt),
            ["x"] = e.ExpiresAt is { } expires ? Values.Ticks(expires) : null,
        }.Pruned();
}
