// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="IVerifierRecordStore"/> over <c>Aggregates</c>, partition <c>vr:{agent}</c>: a scored report is
/// <c>s:{reverse ticks}:{claim}</c> and a missed deadline <c>n:{reverse ticks}:{claim}</c>, so the latest come first.
/// </summary>
public sealed class AzureVerifierRecordStore(StorageTables tables) : IVerifierRecordStore
{
    private const string Scored = "s:";
    private const string Missed = "n:";

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public Task RecordAsync(VerifierMark mark, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mark);
        string at = (DateTimeOffset.MaxValue.UtcTicks - mark.At.UtcTicks).ToString("D19", CultureInfo.InvariantCulture);
        TableEntity row = new TableEntity(Partition(mark.AgentId), $"{(mark.Right is null ? Missed : Scored)}{at}:{mark.ClaimId}")
        {
            ["c"] = mark.ClaimId.ToString(),
            ["at"] = Values.Ticks(mark.At),
            ["r"] = mark.Right,
        }.Pruned();
        return _tables.Aggregates.UpsertEntityAsync(row, TableUpdateMode.Replace, cancellationToken);
    }

    public Task<IReadOnlyList<VerifierMark>> ListScoredAsync(QxId agentId, int limit, CancellationToken cancellationToken) => ListAsync(agentId, Scored, limit, cancellationToken);

    public Task<IReadOnlyList<VerifierMark>> ListMissedAsync(QxId agentId, int limit, CancellationToken cancellationToken) => ListAsync(agentId, Missed, limit, cancellationToken);

    private async Task<IReadOnlyList<VerifierMark>> ListAsync(QxId agentId, string prefix, int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        List<VerifierMark> marks = [];
        await foreach (TableEntity row in _tables.Aggregates.QueryAsync<TableEntity>(TableOperations.PrefixFilter(Partition(agentId), prefix), maxPerPage: limit, cancellationToken: cancellationToken))
        {
            marks.Add(new VerifierMark(agentId, Values.Id(row, "c"), Values.Time(row, "at"), prefix == Scored ? Values.Bool(row, "r") : null));
            if (marks.Count == limit)
            {
                break;
            }
        }

        return marks;
    }

    private static string Partition(QxId agentId) => $"vr:{agentId}";
}
