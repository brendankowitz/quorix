// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="IAggregateReadinessStore"/> in the <c>Aggregates</c> table's <c>rb</c> partition: a <c>ready:{family}</c>
/// row per authoritative family and a <c>pass:{job}</c> row (<c>i</c> the pass ID, <c>t</c> its start) per rebuild pass
/// in progress. Kept beside the aggregates, so deleting the table closes every family and ends every pass.
/// </summary>
public sealed class AzureAggregateReadinessStore(StorageTables tables) : IAggregateReadinessStore
{
    private const string Partition = "rb";
    private const string ReadyPrefix = "ready:";

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<IReadOnlySet<AggregateFamily>> GetReadyAsync(CancellationToken cancellationToken)
    {
        HashSet<AggregateFamily> ready = [];
        foreach (TableEntity row in await _tables.Aggregates.QueryPrefixAsync(Partition, ReadyPrefix, cancellationToken))
        {
            if (int.TryParse(row.RowKey.AsSpan(ReadyPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int family)
                && Enum.IsDefined((AggregateFamily)family))
            {
                ready.Add((AggregateFamily)family);
            }
        }

        return ready;
    }

    public async Task<RebuildPass> BeginPassAsync(string job, DateTimeOffset at, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(job);
        while (true)
        {
            if (await _tables.Aggregates.GetAsync(Partition, PassRow(job), cancellationToken) is { } row)
            {
                return ToPass(row);
            }

            RebuildPass started = new(Guid.NewGuid().ToString("N"), at);
            if (await _tables.Aggregates.TryAddAsync(new TableEntity(Partition, PassRow(job)) { ["i"] = started.Id, ["t"] = Values.Ticks(at) }, cancellationToken) is not null)
            {
                return started;
            }

            // Another run started the pass first: join it.
        }
    }

    public async Task FinishPassAsync(string job, RebuildPass pass, IReadOnlyCollection<AggregateFamily> families, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(job);
        ArgumentNullException.ThrowIfNull(pass);
        ArgumentNullException.ThrowIfNull(families);
        if (await _tables.Aggregates.GetAsync(Partition, PassRow(job), cancellationToken) is not { } row || ToPass(row) != pass)
        {
            return;
        }

        // One transaction: the families become ready exactly when the pass that proved them ends, and only while that
        // pass row is still the one read.
        List<TableTransactionAction> actions =
        [
            .. families.Distinct().Select(f => new TableTransactionAction(
                TableTransactionActionType.UpsertReplace,
                new TableEntity(Partition, ReadyRow(f)) { ["p"] = pass.Id })),
            new TableTransactionAction(TableTransactionActionType.Delete, row, row.ETag),
        ];
        await _tables.Aggregates.TrySubmitAsync(actions, cancellationToken);
    }

    /// <summary>
    /// Marks every family ready when the account holds no thesis and no learning: with no data written before the
    /// aggregates existed, they are complete from the start. Called at start-up; a database with any thesis or learning
    /// is left to the rebuild jobs.
    /// </summary>
    public async Task MarkReadyWhenEmptyAsync(CancellationToken cancellationToken)
    {
        if (await AnyAsync(_tables.Theses, cancellationToken) || await AnyAsync(_tables.Learnings, cancellationToken))
        {
            return;
        }

        List<TableTransactionAction> actions =
        [
            .. Enum.GetValues<AggregateFamily>().Select(f => new TableTransactionAction(
                TableTransactionActionType.UpsertReplace,
                new TableEntity(Partition, ReadyRow(f)) { ["p"] = "empty" })),
        ];
        await _tables.Aggregates.TrySubmitAsync(actions, cancellationToken);
    }

    private static async Task<bool> AnyAsync(TableClient table, CancellationToken cancellationToken)
    {
        await foreach (Azure.Page<TableEntity> page in table.QueryAsync<TableEntity>(maxPerPage: 1, select: ["PartitionKey"], cancellationToken: cancellationToken).AsPages(pageSizeHint: 1))
        {
            if (page.Values.Count > 0)
            {
                return true;
            }

            if (page.ContinuationToken is null)
            {
                break;
            }
        }

        return false;
    }

    private static string PassRow(string job) => $"pass:{job}";

    private static string ReadyRow(AggregateFamily family) => string.Create(CultureInfo.InvariantCulture, $"{ReadyPrefix}{(int)family}");

    private static RebuildPass ToPass(TableEntity row) => new(row.GetString("i") ?? throw new InvalidDataException("A rebuild pass row has no ID."), Values.Time(row, "t"));
}
