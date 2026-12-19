// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Units;

namespace Quorix.DataLayer.AzureStorage.Mapping;

/// <summary>Learning rows in the <c>Learnings</c> table: the definition and per-context states.</summary>
internal static class LearningEntities
{
    public static TableEntity Head(Learning l, ContentHash hash) =>
        new(StorageKeys.ObjectPartition(l.Id), StorageKeys.Head)
        {
            ["a"] = l.AgentId.ToString(),
            ["o"] = l.OwnerId.ToString(),
            ["cx"] = l.Context.Canonical,
            ["cd"] = l.Condition,
            ["pm"] = (int)l.Adjustment.Parameter,
            ["dl"] = l.Adjustment.Delta.Micros,
            ["dr"] = (int)l.Direction,
            ["df"] = Values.Ids(l.DerivedFrom),
            ["p"] = Values.Ticks(l.PublishedAt),
            ["h"] = hash.Value,
        };

    public static Learning ToLearning(TableEntity e) => new(
        Values.PartitionId(e),
        Values.Id(e, "a"),
        Values.Id(e, "o"),
        Values.Context(e, "cx"),
        Values.String(e, "cd"),
        new ParameterAdjustment(Values.Enum<StrategyParameter>(e, "pm"), new MetricValue(Values.Long(e, "dl"))),
        Values.Enum<LearningDirection>(e, "dr"),
        Values.Ids(e, "df"),
        Values.Time(e, "p"));

    public static TableEntity State(LearningContextState s) =>
        new(StorageKeys.ObjectPartition(s.LearningId), StorageKeys.ContextRow(s.Context.Hash))
        {
            ["cx"] = s.Context.Canonical,
            ["st"] = (int)s.Status,
            ["s"] = s.SupportingCount,
            ["c"] = s.ContradictingCount,
            ["rs"] = s.Reason,
            ["u"] = Values.Ticks(s.UpdatedAt),
            ["ad"] = s.AdoptedSince is { } adopted ? Values.Ticks(adopted) : null,
            ["sl"] = s.SupportLapsesAt is { } lapses ? Values.Ticks(lapses) : null,
        };

    public static LearningContextState ToState(TableEntity e) => new(
        Values.PartitionId(e),
        Values.Context(e, "cx"),
        Values.Enum<LearningStatus>(e, "st"),
        Values.Int(e, "s"),
        Values.Int(e, "c"),
        Values.String(e, "rs"),
        Values.Time(e, "u"))
    {
        AdoptedSince = Values.OptionalTime(e, "ad"),
        SupportLapsesAt = Values.OptionalTime(e, "sl"),
    };
}
