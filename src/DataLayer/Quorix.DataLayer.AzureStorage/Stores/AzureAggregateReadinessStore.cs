// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Azure;
using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="IAggregateReadinessStore"/> in the <c>Jobs</c> table's <c>readiness</c> partition, apart from the
/// <c>Aggregates</c> table it describes: a <c>state</c> row (<c>e</c> the reset epoch, moved on when a reset begins and
/// again when it deletes the table, <c>r</c> true while a reset is in
/// progress, <c>t</c> when it began, <c>d</c> and <c>dt</c> the execution that claimed the table's deletion and when,
/// <c>x</c> true once that execution deleted the <c>Aggregates</c> table), a <c>ready:{family}</c>
/// row per authoritative family, and a <c>pass:{job}</c> row per rebuild pass in progress (<c>i</c> the pass ID, <c>t</c>
/// its start, <c>e</c> the epoch it began in, <c>f</c> true once an item failed). Every change that opens or closes a
/// family is one transaction conditional on the <c>state</c> row read, so a pass begun before a reset can never open a
/// family after it. A reset clears the aggregates by deleting the <c>Aggregates</c> table and creating it again: a write
/// racing it either lands before the deletion and is cleared, fails, or lands in the new, empty table.
/// </summary>
public sealed class AzureAggregateReadinessStore(StorageTables tables, TimeProvider? timeProvider = null) : IAggregateReadinessStore
{
    /// <summary>
    /// How long one execution's claim on the deletion stands before another may take it over: far longer than deleting a
    /// table takes, so only a stopped execution loses its claim.
    /// </summary>
    public static readonly TimeSpan ClaimLease = TimeSpan.FromMinutes(5);

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    private const string Partition = "readiness";
    private const string StateRow = "state";
    private const string ReadyPrefix = "ready:";
    private const int MaxAttempts = 8;

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<IReadOnlySet<AggregateFamily>> GetReadyAsync(CancellationToken cancellationToken)
    {
        HashSet<AggregateFamily> ready = [];
        foreach (TableEntity row in await _tables.Jobs.QueryPrefixAsync(Partition, ReadyPrefix, cancellationToken))
        {
            if (int.TryParse(row.RowKey.AsSpan(ReadyPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int family)
                && Enum.IsDefined((AggregateFamily)family))
            {
                ready.Add((AggregateFamily)family);
            }
        }

        return ready;
    }

    public async Task<long> GetEpochAsync(CancellationToken cancellationToken) =>
        State(await _tables.Jobs.GetAsync(Partition, StateRow, cancellationToken)).Epoch;

    public async Task<AggregateResetState> GetResetStateAsync(CancellationToken cancellationToken)
    {
        (long epoch, bool resetting) = State(await _tables.Jobs.GetAsync(Partition, StateRow, cancellationToken));
        return new AggregateResetState(epoch, resetting);
    }

    public async Task<RebuildPass?> BeginPassAsync(string job, DateTimeOffset at, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(job);
        for (int attempt = 1; ; attempt++)
        {
            (long epoch, bool resetting) = State(await _tables.Jobs.GetAsync(Partition, StateRow, cancellationToken));
            if (resetting)
            {
                return null;
            }

            if (await _tables.Jobs.GetAsync(Partition, PassRow(job), cancellationToken) is { } row)
            {
                if ((row.GetInt64("e") ?? 0) == epoch)
                {
                    return ToPass(row);
                }

                // Begun before the last reset: it proves nothing about the aggregates as they are now.
                await _tables.Jobs.DeleteIfUnchangedAsync(row, cancellationToken);
            }
            else
            {
                RebuildPass started = new(Guid.NewGuid().ToString("N"), at) { Epoch = epoch };
                if (await _tables.Jobs.TryAddAsync(new TableEntity(Partition, PassRow(job)) { ["i"] = started.Id, ["t"] = Values.Ticks(at), ["e"] = epoch }, cancellationToken) is not null)
                {
                    return started;
                }
            }

            // Another run started or ended the pass first: read again.
            ThrowIfExhausted(attempt);
        }
    }

    public async Task RecordPassFailureAsync(string job, RebuildPass pass, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(job);
        ArgumentNullException.ThrowIfNull(pass);
        for (int attempt = 1; ; attempt++)
        {
            if (await _tables.Jobs.GetAsync(Partition, PassRow(job), cancellationToken) is not { } row || ToPass(row).Id != pass.Id || row.GetBoolean("f") == true)
            {
                return;
            }

            if (await _tables.Jobs.TrySubmitAsync(
                [new TableTransactionAction(TableTransactionActionType.UpdateMerge, new TableEntity(Partition, PassRow(job)) { ["f"] = true }, row.ETag)],
                cancellationToken))
            {
                return;
            }

            ThrowIfExhausted(attempt);
        }
    }

    public async Task<bool> FinishPassAsync(string job, RebuildPass pass, IReadOnlyCollection<AggregateFamily> families, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(job);
        ArgumentNullException.ThrowIfNull(pass);
        ArgumentNullException.ThrowIfNull(families);
        for (int attempt = 1; ; attempt++)
        {
            TableEntity? state = await _tables.Jobs.GetAsync(Partition, StateRow, cancellationToken);
            (long epoch, bool resetting) = State(state);
            if (await _tables.Jobs.GetAsync(Partition, PassRow(job), cancellationToken) is not { } row || ToPass(row).Id != pass.Id)
            {
                return false;
            }

            bool proved = row.GetBoolean("f") != true && (row.GetInt64("e") ?? 0) == epoch && !resetting;
            List<TableTransactionAction> actions = [new TableTransactionAction(TableTransactionActionType.Delete, row, row.ETag)];
            if (proved)
            {
                // Conditional on the state row as read: a reset that began meanwhile fails the transaction.
                actions.Add(state is null
                    ? new TableTransactionAction(TableTransactionActionType.Add, new TableEntity(Partition, StateRow) { ["e"] = 0L, ["r"] = false })
                    : new TableTransactionAction(TableTransactionActionType.UpdateMerge, new TableEntity(Partition, StateRow) { ["e"] = epoch }, state.ETag));
                actions.AddRange(families.Distinct().Select(f => new TableTransactionAction(
                    TableTransactionActionType.UpsertReplace,
                    new TableEntity(Partition, ReadyRow(f)) { ["p"] = pass.Id })));
            }

            if (await _tables.Jobs.TrySubmitAsync(actions, cancellationToken))
            {
                return proved;
            }

            ThrowIfExhausted(attempt);
        }
    }

    public async Task<DateTimeOffset> BeginResetAsync(DateTimeOffset at, CancellationToken cancellationToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            TableEntity? state = await _tables.Jobs.GetAsync(Partition, StateRow, cancellationToken);
            (long epoch, bool resetting) = State(state);
            if (resetting)
            {
                return Values.Time(state!, "t");
            }

            // One transaction, conditional on the state row and on every ready row read: a pass that finished meanwhile
            // changed the state row, so this is read again and its families closed too.
            TableEntity updated = new(Partition, StateRow) { ["e"] = epoch + 1, ["r"] = true, ["t"] = Values.Ticks(at), ["x"] = false };
            List<TableTransactionAction> actions =
            [
                state is null
                    ? new TableTransactionAction(TableTransactionActionType.Add, updated)
                    : new TableTransactionAction(TableTransactionActionType.UpdateReplace, updated, state.ETag),
                .. (await _tables.Jobs.QueryPrefixAsync(Partition, ReadyPrefix, cancellationToken))
                    .Select(r => new TableTransactionAction(TableTransactionActionType.Delete, r, r.ETag)),
            ];
            if (await _tables.Jobs.TrySubmitAsync(actions, cancellationToken))
            {
                return at;
            }

            ThrowIfExhausted(attempt);
        }
    }

    public async Task<bool> ClearAggregatesAsync(CancellationToken cancellationToken)
    {
        TableEntity state = await ResettingStateAsync(cancellationToken);
        if (state.GetBoolean("x") != true)
        {
            // One execution owns the deletion: it claims the state row (d, under the ETag it read), checks again under
            // that claim that the reset it claimed is still the one in progress, deletes, and records the deletion
            // conditional on its claim. Another execution waits while the claim is live; it takes over only a claim
            // older than ClaimLease (an execution that stopped), after which the stopped one's re-check fails.
            DateTimeOffset now = _time.GetUtcNow();
            string? owner = state.GetString("d");
            if (owner is not null && now - (Values.OptionalTime(state, "dt") ?? DateTimeOffset.MinValue) < ClaimLease)
            {
                return false;
            }

            long epoch = state.GetInt64("e") ?? 0;
            string claim = Guid.NewGuid().ToString("N");
            if (!await _tables.Jobs.TrySubmitAsync(
                [new TableTransactionAction(TableTransactionActionType.UpdateMerge, new TableEntity(Partition, StateRow) { ["d"] = claim, ["dt"] = Values.Ticks(now) }, state.ETag)],
                cancellationToken))
            {
                return false;
            }

            TableEntity claimed = await ResettingStateAsync(cancellationToken);
            if (claimed.GetString("d") != claim || (claimed.GetInt64("e") ?? 0) != epoch || claimed.GetBoolean("x") == true)
            {
                return false;
            }

            try
            {
                await _tables.Aggregates.DeleteAsync(cancellationToken);
            }
            catch (RequestFailedException exception) when (exception.Status == 404)
            {
                // Already deleted.
            }

            // Recorded only under the claim: a takeover since means the taker deletes and records it itself. The epoch
            // moves on again with it, so a completeness mark written by a write that read the epoch before the deletion
            // (whose earlier rows it took) vouches for nothing.
            if (!await _tables.Jobs.TrySubmitAsync(
                [new TableTransactionAction(TableTransactionActionType.UpdateMerge, new TableEntity(Partition, StateRow) { ["x"] = true, ["e"] = epoch + 1 }, claimed.ETag)],
                cancellationToken))
            {
                return false;
            }
        }

        // Created, not "created if absent": that call answers a conflict with a response rather than an exception, so a
        // table still being deleted would read as recreated. A conflict is either the table already back (done) or the
        // old one still being deleted (it can take a minute or more: not done, the step runs again).
        try
        {
            await _tables.Aggregates.CreateAsync(cancellationToken);
            return true;
        }
        catch (RequestFailedException exception) when (exception.Status == 409 && exception.ErrorCode == TableAlreadyExists)
        {
            return true;
        }
        catch (RequestFailedException exception) when (exception.Status == 409 && exception.ErrorCode == TableBeingDeleted)
        {
            return false;
        }
    }

    private const string TableAlreadyExists = "TableAlreadyExists";

    private const string TableBeingDeleted = "TableBeingDeleted";

    public async Task EndResetAsync(CancellationToken cancellationToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            if (await _tables.Jobs.GetAsync(Partition, StateRow, cancellationToken) is not { } state || state.GetBoolean("r") != true)
            {
                return;
            }

            if (state.GetBoolean("x") != true)
            {
                throw new InvalidOperationException("The reset has not cleared the aggregates yet; it ends only once ClearAggregatesAsync returned true.");
            }

            // Replaces the row: the claim and the deletion flag go with the reset.
            if (await _tables.Jobs.TrySubmitAsync(
                [new TableTransactionAction(TableTransactionActionType.UpdateReplace, new TableEntity(Partition, StateRow) { ["e"] = state.GetInt64("e") ?? 0, ["r"] = false }, state.ETag)],
                cancellationToken))
            {
                return;
            }

            ThrowIfExhausted(attempt);
        }
    }

    private async Task<TableEntity> ResettingStateAsync(CancellationToken cancellationToken) =>
        await _tables.Jobs.GetAsync(Partition, StateRow, cancellationToken) is { } row && row.GetBoolean("r") == true
            ? row
            : throw new InvalidOperationException("The aggregates are cleared only during a reset.");

    private static (long Epoch, bool Resetting) State(TableEntity? state) => (state?.GetInt64("e") ?? 0, state?.GetBoolean("r") == true);

    private static string PassRow(string job) => $"pass:{job}";

    private static string ReadyRow(AggregateFamily family) => string.Create(CultureInfo.InvariantCulture, $"{ReadyPrefix}{(int)family}");

    private static RebuildPass ToPass(TableEntity row) =>
        new(row.GetString("i") ?? throw new InvalidDataException("A rebuild pass row has no ID."), Values.Time(row, "t"), row.GetBoolean("f") == true)
        {
            Epoch = row.GetInt64("e") ?? 0,
        };

    private static void ThrowIfExhausted(int attempt)
    {
        if (attempt >= MaxAttempts)
        {
            throw new InvalidOperationException("The aggregate readiness kept changing; run the job again.");
        }
    }
}
