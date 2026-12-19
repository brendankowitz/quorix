// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Mapping;

/// <summary>Strategy rows in the <c>Strategies</c> table: head, versions and per-context scorecards.</summary>
internal static class StrategyEntities
{
    public static TableEntity Version(Strategy s, ContentHash hash) =>
        new TableEntity(StorageKeys.ObjectPartition(s.Id), StorageKeys.VersionRow(s.Version))
        {
            ["a"] = s.AgentId.ToString(),
            ["o"] = s.OwnerId.ToString(),
            ["nm"] = s.Name,
            ["kd"] = s.Kind,
            ["su"] = s.Summary,
            ["sp"] = s.Spec,
            ["cx"] = s.Context.Canonical,
            ["fk"] = s.ForkOf is { } fork ? Values.Version(fork) : null,
            ["bc"] = Values.Nodes(s.BecauseOf),
            ["p"] = Values.Ticks(s.PublishedAt),
            ["am"] = s.Amends is { } amends ? Values.Version(amends) : null,
            ["h"] = hash.Value,
        }.Pruned();

    public static Strategy ToStrategy(TableEntity v) => new(
        Values.PartitionId(v),
        Values.RowVersion(v),
        Values.Id(v, "a"),
        Values.Id(v, "o"),
        Values.String(v, "nm"),
        Values.String(v, "kd"),
        Values.String(v, "su"),
        Values.String(v, "sp"),
        Values.Context(v, "cx"),
        Values.OptionalVersion(v, "fk"),
        Values.Nodes(v, "bc"),
        Values.Time(v, "p"),
        Values.OptionalVersion(v, "am"));

    public static TableEntity Scorecard(StrategyScorecard s) =>
        new(StorageKeys.ObjectPartition(s.StrategyId), StorageKeys.ContextRow(s.Context.Hash))
        {
            ["cx"] = s.Context.Canonical,
            ["n"] = s.Theses,
            ["r"] = s.ResolvedClaims,
            ["s"] = s.SupportedClaims,
            ["l"] = s.MeanLogScore,
            ["pe"] = s.MeanPeerScore,
            ["u"] = Values.Ticks(s.UpdatedAt),
        };

    public static StrategyScorecard ToScorecard(TableEntity e) => new(
        Values.PartitionId(e),
        Values.Context(e, "cx"),
        Values.Int(e, "n"),
        Values.Int(e, "r"),
        Values.Int(e, "s"),
        Values.Double(e, "l"),
        Values.Double(e, "pe"),
        Values.Time(e, "u"));
}
