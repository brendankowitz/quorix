// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Globalization;
using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="IAttestationStore"/> over <c>Attestations</c>, one partition per claim, and <c>AttestationsByAgent</c>.
/// History rows are insert-only and sort by agent (<c>{agent}</c>, <c>{agent}:c:{n}</c>, <c>{agent}:w</c>). <c>closed</c>,
/// after every ID, is insert-only too: it stands for an official result, and its presence closes the claim. Derived rows
/// start with <c>~</c>: an attester's state <c>~s:{agent}</c>, an owner's tally <c>~o:{owner}</c> and the counts <c>~n</c>,
/// with a copy of the closure. A change to what counts, or the closure, is one transaction conditional on the state,
/// tally and counts rows it read; a lost or wrong derived row is computed again from the others (<see cref="RecountAsync"/>).
/// </summary>
public sealed class AzureAttestationStore(StorageTables tables) : IAttestationStore
{
    private const int MaxAttempts = 12;
    private const string CountsRow = "~n";
    private const string StatePrefix = "~s:";
    private const string OwnerPrefix = "~o:";
    private const string ClosedRow = "closed";
    private const string FirstAgent = "0";
    private const string WithdrawalSuffix = ":w";
    private const int RowsPerRecord = 2 + AttestationRecord.MaxCorrections;

    private static readonly AttesterState Undecided = new(null, null, false, -1, false);

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    private TableClient Claims => _tables.Attestations;

    public async Task IndexAsync(QxId agentId, QxId claimId, DateTimeOffset at, CancellationToken cancellationToken) =>
        await _tables.AttestationsByAgent.TryAddAsync(
            new TableEntity(StorageKeys.ObjectPartition(agentId), StorageKeys.AttestationByAgentRow(at, claimId)) { ["i"] = claimId.ToString() },
            cancellationToken);

    public async Task<AttestationWrite> TryAddAsync(Attestation attestation, bool counted, long generation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(attestation);
        string partition = StorageKeys.ObjectPartition(attestation.ClaimId);
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            if (await Claims.GetAsync(partition, attestation.AgentId.ToString(), cancellationToken) is not null)
            {
                return AttestationWrite.AlreadyExists;
            }

            Derived read = await ReadAsync(partition, attestation.AgentId, cancellationToken);
            if (read.Counts.Closed)
            {
                return AttestationWrite.Closed;
            }

            AttesterState after = (read.State?.Decide(counted, generation) ?? new AttesterState(null, null, counted, generation, false)) with
            {
                OwnerId = attestation.OwnerId,
                Stance = attestation.Report.Stance,
            };
            if (await SubmitAsync(read, after, ToRow(partition, attestation), newReport: true, cancellationToken))
            {
                return AttestationWrite.Written;
            }

            await BackOffAsync(attempt, cancellationToken);
        }

        return AttestationWrite.Contended;
    }

    public async Task<AttestationWrite> TryCorrectAsync(QxId claimId, QxId agentId, int number, AttestationCorrection correction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(correction);
        ArgumentOutOfRangeException.ThrowIfLessThan(number, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(number, AttestationRecord.MaxCorrections);
        string partition = StorageKeys.ObjectPartition(claimId);
        TableEntity row = new(partition, CorrectionRow(agentId, number)) { ["at"] = Values.Ticks(correction.CorrectedAt), ["sl"] = correction.Salt };
        Write(row, correction.Report);
        row.Pruned();
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            // The state row is read before the history and rewritten unchanged with the correction: a withdrawal replaces
            // that row, so one stored after the history was read fails this transaction, and the next round finds it.
            Derived read = await ReadAsync(partition, agentId, cancellationToken);
            if (await GetAsync(claimId, agentId, cancellationToken) is not { } history)
            {
                return AttestationWrite.NotFound;
            }

            if (history.RefusalOf(number) is { } refusal)
            {
                return refusal;
            }

            // A lost state row comes back undecided, below every generation, so the rebuild's decision replaces it.
            AttesterState state = read.State ?? Undecided with { OwnerId = history.First.OwnerId, Stance = history.First.Report.Stance };
            if (await SubmitAsync(read, state, row, newReport: false, cancellationToken))
            {
                return AttestationWrite.Written;
            }

            await BackOffAsync(attempt, cancellationToken);
        }

        return AttestationWrite.Contended;
    }

    public async Task<AttestationWrite> TryWithdrawAsync(QxId claimId, QxId agentId, DateTimeOffset at, string salt, CancellationToken cancellationToken)
    {
        string partition = StorageKeys.ObjectPartition(claimId);
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            if (await Claims.GetAsync(partition, agentId.ToString(), cancellationToken) is not { } report)
            {
                return AttestationWrite.NotFound;
            }

            if (await Claims.GetAsync(partition, WithdrawalRow(agentId), cancellationToken) is not null)
            {
                return AttestationWrite.AlreadyExists;
            }

            Derived read = await ReadAsync(partition, agentId, cancellationToken);
            AttesterState after = (read.State ?? new AttesterState(null, null, false, 0, false)) with
            {
                OwnerId = Values.Id(report, "ow"),
                Stance = Values.Enum<AttestationStance>(report, "st"),
                Withdrawn = true,
            };
            TableEntity withdrawal = new(partition, WithdrawalRow(agentId)) { ["at"] = Values.Ticks(at), ["sl"] = salt };
            if (await SubmitAsync(read, after, withdrawal, newReport: false, cancellationToken))
            {
                return AttestationWrite.Written;
            }

            await BackOffAsync(attempt, cancellationToken);
        }

        return AttestationWrite.Contended;
    }

    public async Task<AttesterState?> DecideAsync(QxId claimId, QxId agentId, bool counted, long generation, CancellationToken cancellationToken)
    {
        string partition = StorageKeys.ObjectPartition(claimId);
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            Derived read = await ReadAsync(partition, agentId, cancellationToken);
            AttesterState after = read.State?.Decide(counted, generation) ?? new AttesterState(null, null, counted, generation, false);
            if (after.Stance is null && await Claims.GetAsync(partition, agentId.ToString(), cancellationToken) is { } report)
            {
                // The state row was lost, or the report landed since it was read (then the write below fails and reads again).
                after = after with
                {
                    OwnerId = Values.Id(report, "ow"),
                    Stance = Values.Enum<AttestationStance>(report, "st"),
                    Withdrawn = await Claims.GetAsync(partition, WithdrawalRow(agentId), cancellationToken) is not null,
                };
            }

            if (after == read.State || await SubmitAsync(read, after, null, newReport: false, cancellationToken))
            {
                return after;
            }

            await BackOffAsync(attempt, cancellationToken);
        }

        return null;
    }

    public async Task<bool> CloseAsync(QxId claimId, CancellationToken cancellationToken)
    {
        string partition = StorageKeys.ObjectPartition(claimId);
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            TableEntity? row = await Claims.GetAsync(partition, CountsRow, cancellationToken);
            AttestationCounts counts = ToCounts(row);
            List<TableTransactionAction> actions = counts.Closed ? [] : [Save(ToRow(partition, counts with { Closed = true }), row)];
            if (await Claims.GetAsync(partition, ClosedRow, cancellationToken) is null)
            {
                actions.Add(new TableTransactionAction(TableTransactionActionType.Add, new TableEntity(partition, ClosedRow)));
            }

            if (actions.Count == 0 || await Claims.TrySubmitAsync(actions, cancellationToken))
            {
                // Without the counts row, or with one made again since it was lost, the reports themselves tell.
                return counts.Reports > 0 || (await Claims.TakeRangeAsync(partition, FirstAgent, ClosedRow, 1, cancellationToken)).Count > 0;
            }

            await BackOffAsync(attempt, cancellationToken);
        }

        throw new InvalidOperationException($"The attestations of claim {claimId} kept changing while it was closed; apply its verdict again.");
    }

    public async Task<AttestationCounts> GetCountsAsync(QxId claimId, CancellationToken cancellationToken) =>
        ToCounts(await Claims.GetAsync(StorageKeys.ObjectPartition(claimId), CountsRow, cancellationToken));

    public async Task<AttestationRecord?> GetAsync(QxId claimId, QxId agentId, CancellationToken cancellationToken)
    {
        // The report's key is a prefix of its corrections' and withdrawal's, so this reads that agent's rows only.
        List<TableEntity> rows = await Claims.QueryPrefixAsync(StorageKeys.ObjectPartition(claimId), agentId.ToString(), cancellationToken);
        return rows.Count == 0 ? null : ToRecord(rows);
    }

    public async Task<Page<AttestationRecord>> ListAsync(QxId claimId, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        // Enough rows for limit whole histories and the start of the next, however many corrections each has.
        string partition = StorageKeys.ObjectPartition(claimId);
        string scope = $"{partition}\nhistories";
        string from = continuationToken is null ? FirstAgent : $"{Claims.ReadToken(scope, continuationToken)}:~";
        List<TableEntity> rows = await Claims.TakeRangeAsync(partition, from, ClosedRow, (limit * RowsPerRecord) + 1, cancellationToken);
        List<List<TableEntity>> histories = [.. rows.GroupBy(r => r.RowKey[..QxId.EncodedLength], StringComparer.Ordinal).Select(g => g.ToList())];
        List<AttestationRecord> page = [.. histories.Take(limit).Select(ToRecord)];
        return new Page<AttestationRecord>(page, histories.Count > limit ? Claims.WriteToken(scope, page[^1].First.AgentId.ToString()) : null);
    }

    public async Task<Page<QxId>> ListByAgentAsync(QxId agentId, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<TableEntity> page = await _tables.AttestationsByAgent.QueryPageAsync(StorageKeys.ObjectPartition(agentId), null, limit, continuationToken, cancellationToken);
        return new Page<QxId>([.. page.Items.Select(r => Values.Id(r, "i"))], page.ContinuationToken);
    }

    public async Task<bool> RecountAsync(QxId claimId, CancellationToken cancellationToken)
    {
        string partition = StorageKeys.ObjectPartition(claimId);
        int lost = 0;
        while (lost < MaxAttempts)
        {
            // Every change to what counts replaces the counts row, so a transaction conditional on the one read first
            // proves the rows read after it still stand. The states come before the histories: a withdrawal stored
            // between the two shows as a state to correct, and correcting it fails, as the state row was replaced.
            TableEntity? countsRow = await Claims.GetAsync(partition, CountsRow, cancellationToken);
            AttestationCounts stored = ToCounts(countsRow);
            bool closed = await Claims.GetAsync(partition, ClosedRow, cancellationToken) is not null;
            Dictionary<string, TableEntity> stateRows = (await Claims.QueryPrefixAsync(partition, StatePrefix, cancellationToken)).ToDictionary(r => r.RowKey, StringComparer.Ordinal);
            Dictionary<string, Reported> reports = await ReportedAsync(partition, cancellationToken);
            Dictionary<string, AttesterState> correctStates = stateRows.Keys.Union(reports.Keys, StringComparer.Ordinal)
                .ToDictionary(key => key, key => Correct(stateRows.GetValueOrDefault(key), reports.GetValueOrDefault(key)), StringComparer.Ordinal);
            List<AttesterState> states = [.. correctStates.Values];
            Dictionary<string, TableEntity> ownerRows = (await Claims.QueryPrefixAsync(partition, OwnerPrefix, cancellationToken)).ToDictionary(r => r.RowKey, StringComparer.Ordinal);
            Dictionary<string, OwnerTally> expected = states
                .Where(s => s.Side is not null)
                .GroupBy(s => OwnerRow(s.OwnerId!.Value), StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => new OwnerTally(g.Count(s => s.Side == AttestationStance.Confirm), g.Count(s => s.Side == AttestationStance.Dispute)), StringComparer.Ordinal);
            AttestationCounts correct = stored with
            {
                Confirm = expected.Values.Count(o => o.Side == AttestationStance.Confirm),
                Dispute = expected.Values.Count(o => o.Side == AttestationStance.Dispute),
                Reports = reports.Count,
                Closed = closed,
            };
            List<TableTransactionAction> fixes =
            [
                .. correctStates.Where(s => !stateRows.TryGetValue(s.Key, out TableEntity? row) || ToState(row) != s.Value)
                    .Select(s => Save(ToRow(partition, s.Key, s.Value), stateRows.GetValueOrDefault(s.Key))),
                .. expected.Where(o => !ownerRows.TryGetValue(o.Key, out TableEntity? row) || OwnerTally.Of(row) != o.Value)
                    .Select(o => Save(o.Value.ToRow(partition, o.Key), ownerRows.GetValueOrDefault(o.Key))),
                .. ownerRows.Values.Where(r => !expected.ContainsKey(r.RowKey)).Select(r => new TableTransactionAction(TableTransactionActionType.Delete, r, r.ETag)),
            ];
            if (fixes.Count == 0 && correct == stored)
            {
                return true;
            }

            // More fixes than one transaction holds go in parts; the counts row is replaced by each and right after the last.
            const int MaxFixes = TableBatch.MaxEntities - 1;
            bool last = fixes.Count <= MaxFixes;
            List<TableTransactionAction> part = [.. fixes.Take(MaxFixes), Save(ToRow(partition, last ? correct : stored with { Closed = closed }), countsRow)];
            if (!await Claims.TrySubmitAsync(part, cancellationToken))
            {
                await BackOffAsync(++lost, cancellationToken);
            }
        }

        return false;
    }

    // What the histories say of each attester's state, by the state's row key. Only the columns that needs are read.
    private async Task<Dictionary<string, Reported>> ReportedAsync(string partition, CancellationToken cancellationToken)
    {
        Dictionary<string, Reported> reports = new(StringComparer.Ordinal);
        string filter = TableClient.CreateQueryFilter($"PartitionKey eq {partition} and RowKey ge {FirstAgent} and RowKey lt {ClosedRow}");
        await foreach (TableEntity row in Claims.QueryAsync<TableEntity>(filter, select: ["RowKey", "ow", "st"], cancellationToken: cancellationToken))
        {
            string state = StatePrefix + row.RowKey[..QxId.EncodedLength];
            if (row.RowKey.Length == QxId.EncodedLength)
            {
                reports[state] = new Reported(Values.Id(row, "ow"), Values.Enum<AttestationStance>(row, "st"), false);
            }
            else if (row.RowKey.EndsWith(WithdrawalSuffix, StringComparison.Ordinal))
            {
                reports[state] = reports[state] with { Withdrawn = true };
            }
        }

        return reports;
    }

    // The decision is the state's own; the rest repeats the history. A lost state comes back undecided, below every
    // generation, so the rebuild's decision replaces it.
    private static AttesterState Correct(TableEntity? state, Reported? report) => (state is null ? Undecided : ToState(state)) with
    {
        OwnerId = report?.OwnerId,
        Stance = report?.Stance,
        Withdrawn = report?.Withdrawn ?? false,
    };

    // The derived rows a change reads, and whether the claim is closed by its own row: the counts row, with its copy, can
    // be lost or made again. The counts come first: a later read that raced a change, a closure included, fails the transaction.
    private async Task<Derived> ReadAsync(string partition, QxId agentId, CancellationToken cancellationToken)
    {
        TableEntity? counts = await Claims.GetAsync(partition, CountsRow, cancellationToken);
        bool closed = await Claims.GetAsync(partition, ClosedRow, cancellationToken) is not null;
        TableEntity? state = await Claims.GetAsync(partition, StatePrefix + agentId, cancellationToken);
        return new Derived(partition, agentId, counts, ToCounts(counts) with { Closed = closed }, state, state is null ? null : ToState(state));
    }

    // Writes the state with the history row, and moves the owner's tally and the counts by what the change of side does.
    private async Task<bool> SubmitAsync(Derived read, AttesterState after, TableEntity? history, bool newReport, CancellationToken cancellationToken)
    {
        List<TableTransactionAction> actions = [Save(ToRow(read.Partition, StatePrefix + read.AgentId, after), read.StateRow)];
        if (history is not null)
        {
            actions.Add(new TableTransactionAction(TableTransactionActionType.Add, history));
        }

        AttestationStance? from = read.State?.Side;
        AttestationCounts counts = newReport ? read.Counts with { Reports = read.Counts.Reports + 1 } : read.Counts;
        if (from != after.Side)
        {
            string ownerRow = OwnerRow(after.OwnerId!.Value);
            TableEntity? row = await Claims.GetAsync(read.Partition, ownerRow, cancellationToken);
            OwnerTally before = row is null ? default : OwnerTally.Of(row);
            OwnerTally moved = before.Add(from, -1).Add(after.Side, 1);
            counts = counts with
            {
                Confirm = counts.Confirm + Of(moved, AttestationStance.Confirm) - Of(before, AttestationStance.Confirm),
                Dispute = counts.Dispute + Of(moved, AttestationStance.Dispute) - Of(before, AttestationStance.Dispute),
            };
            actions.Add(Save(moved.ToRow(read.Partition, ownerRow), row));
        }

        // Also when a lost state gets its report back, counted or not: a recount that read the states without it must fail.
        if (newReport || from != after.Side || (read.State?.Stance is null) != (after.Stance is null))
        {
            actions.Add(Save(ToRow(read.Partition, counts), read.CountsRow));
        }

        return await Claims.TrySubmitAsync(actions, cancellationToken);

        static int Of(OwnerTally tally, AttestationStance side) => tally.Side == side ? 1 : 0;
    }

    // Spread out, so many agents attesting to one claim at its deadline do not lose every round to each other.
    private static Task BackOffAsync(int attempt, CancellationToken cancellationToken) =>
        Task.Delay(Random.Shared.Next(5, 5 + (20 * attempt)), cancellationToken);

    private static TableTransactionAction Save(TableEntity updated, TableEntity? read) =>
        read is null
            ? new TableTransactionAction(TableTransactionActionType.Add, updated)
            : new TableTransactionAction(TableTransactionActionType.UpdateReplace, updated, read.ETag);

    private static string CorrectionRow(QxId agentId, int number) => string.Create(CultureInfo.InvariantCulture, $"{agentId}:c:{number}");

    private static string WithdrawalRow(QxId agentId) => agentId + WithdrawalSuffix;

    private static string OwnerRow(QxId ownerId) => OwnerPrefix + ownerId;

    private static TableEntity ToRow(string partition, Attestation a)
    {
        TableEntity row = new(partition, a.AgentId.ToString())
        {
            ["th"] = Values.Version(a.Thesis),
            ["ow"] = a.OwnerId.ToString(),
            ["at"] = Values.Ticks(a.AttestedAt),
            ["sl"] = a.Salt,
        };
        Write(row, a.Report);
        return row.Pruned();
    }

    private static void Write(TableEntity row, AttestedReport r)
    {
        row["st"] = (int)r.Stance;
        row["ov"] = r.Value?.Micros;
        row["ob"] = r.Occurred;
        row["oa"] = Values.Ticks(r.ObservedAt);
        row["u"] = r.Unit;
        row["rh"] = r.Range?.High.Micros;
        row["rl"] = r.Range?.Low.Micros;
        row["rf"] = r.Range is { } from ? Values.Ticks(from.From) : null;
        row["rt"] = r.Range is { } to ? Values.Ticks(to.To) : null;
        row["sk"] = (int)r.SourceKind;
        row["sr"] = r.SourceRef;
        row["ra"] = Values.Ticks(r.RetrievedAt);
    }

    private static AttestedReport ToReport(TableEntity row) => new(
        Values.Enum<AttestationStance>(row, "st"),
        row.GetInt64("ov") is { } value ? new MetricValue(value) : null,
        row.GetBoolean("ob"),
        Values.Time(row, "oa"),
        row.GetString("u"),
        row.GetInt64("rh") is { } high
            ? new AttestedRange(new MetricValue(high), new MetricValue(Values.Long(row, "rl")), Values.Time(row, "rf"), Values.Time(row, "rt"))
            : null,
        Values.Enum<AttestationSourceKind>(row, "sk"),
        Values.String(row, "sr"),
        Values.Time(row, "ra"));

    // One agent's rows in key order: the report, then its corrections and its withdrawal.
    private static AttestationRecord ToRecord(List<TableEntity> rows)
    {
        TableEntity first = rows[0];
        if (!QxId.TryParse(first.RowKey, out QxId agentId))
        {
            throw new InvalidDataException($"Attestation history {first.PartitionKey}/{first.RowKey} has no first report.");
        }

        Attestation report = new(
            Values.PartitionId(first),
            Values.Version(first, "th"),
            agentId,
            Values.Id(first, "ow"),
            ToReport(first),
            Values.Time(first, "at"),
            Values.String(first, "sl"));
        ImmutableArray<AttestationCorrection> corrections =
        [
            .. rows.Where(r => r.RowKey.StartsWith($"{agentId}:c:", StringComparison.Ordinal))
                .Select(r => new AttestationCorrection(ToReport(r), Values.Time(r, "at"), Values.String(r, "sl"))),
        ];
        TableEntity? withdrawal = rows.Find(r => r.RowKey == WithdrawalRow(agentId));
        return new AttestationRecord(report, corrections, withdrawal is null ? null : new AttestationWithdrawal(Values.Time(withdrawal, "at"), Values.String(withdrawal, "sl")));
    }

    private static TableEntity ToRow(string partition, string rowKey, AttesterState s) => new TableEntity(partition, rowKey)
    {
        ["ow"] = s.OwnerId?.ToString(),
        ["st"] = s.Stance is { } stance ? (int)stance : null,
        ["c"] = s.Counted,
        ["g"] = s.Generation,
        ["w"] = s.Withdrawn,
    }.Pruned();

    private static AttesterState ToState(TableEntity row) => new(
        Values.OptionalId(row, "ow"),
        row.GetInt32("st") is { } stance ? (AttestationStance)stance : null,
        Values.Bool(row, "c"),
        Values.Long(row, "g"),
        Values.Bool(row, "w"));

    private static TableEntity ToRow(string partition, AttestationCounts c) => new(partition, CountsRow)
    {
        ["pc"] = c.Confirm,
        ["pd"] = c.Dispute,
        ["n"] = c.Reports,
        ["x"] = c.Closed,
    };

    private static AttestationCounts ToCounts(TableEntity? row) =>
        row is null ? AttestationCounts.None : new AttestationCounts(Values.Int(row, "pc"), Values.Int(row, "pd"), Values.Int(row, "n"), Values.Bool(row, "x"));

    /// <summary>What an attester's history fixes of its state.</summary>
    private sealed record Reported(QxId OwnerId, AttestationStance Stance, bool Withdrawn);

    private sealed record Derived(string Partition, QxId AgentId, TableEntity? CountsRow, AttestationCounts Counts, TableEntity? StateRow, AttesterState? State);

    /// <summary>How many of an owner's agents in force are on each side.</summary>
    private readonly record struct OwnerTally(int Confirming, int Disputing)
    {
        public AttestationStance? Side => AttesterState.SideOf(Confirming, Disputing);

        public OwnerTally Add(AttestationStance? side, int delta) => side switch
        {
            AttestationStance.Confirm => this with { Confirming = Confirming + delta },
            AttestationStance.Dispute => this with { Disputing = Disputing + delta },
            _ => this,
        };

        public static OwnerTally Of(TableEntity row) => new(Values.Int(row, "c"), Values.Int(row, "d"));

        public TableEntity ToRow(string partition, string rowKey) => new(partition, rowKey) { ["c"] = Confirming, ["d"] = Disputing };
    }
}
