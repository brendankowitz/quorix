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
/// start with <c>~</c>: an attester's state <c>~s:{agent}</c>, <c>~d:{agent}</c> when that was first stored before any
/// report (no history would show that it was lost), an owner's tally <c>~o:{owner}</c> and the counts <c>~n</c>,
/// with a copy of the closure. A change to what counts, or the closure, is one transaction conditional on the state,
/// tally and counts rows it read, so no write makes a derived row wrong. Only damage from outside can, and no write heals
/// it: one that finds the rows it read contradicting each other or the agent's history changes nothing and throws
/// <see cref="DamagedAttestationsException"/>. The aggregates rebuild computes the claim again from its histories
/// (<see cref="RecountAsync"/>).
/// </summary>
public sealed class AzureAttestationStore(StorageTables tables) : IAttestationStore
{
    private const int MaxAttempts = 12;
    private const string CountsRow = "~n";
    private const string StatePrefix = "~s:";
    private const string OwnerPrefix = "~o:";
    private const string DecidedPrefix = "~d:";
    private const string ClosedRow = "closed";
    private const string FirstAgent = "0";
    private const string WithdrawalSuffix = ":w";
    private const int RowsPerRecord = 2 + AttestationRecord.MaxCorrections;

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    private TableClient Claims => _tables.Attestations;

    public async Task IndexAsync(QxId agentId, QxId claimId, DateTimeOffset at, CancellationToken cancellationToken) =>
        await _tables.AttestationsByAgent.TryAddAsync(
            new TableEntity(StorageKeys.ObjectPartition(agentId), StorageKeys.AttestationByAgentRow(at, claimId)) { ["i"] = claimId.ToString() },
            cancellationToken);

    public Task<AttestationWrite> TryAddAsync(Attestation attestation, bool counted, long generation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(attestation);
        TableEntity row = ToRow(StorageKeys.ObjectPartition(attestation.ClaimId), attestation);
        return ChangeAsync(attestation.ClaimId, attestation.AgentId, Report, cancellationToken);

        Change Report(Derived read) =>
            read.History is not null ? new Change(AttestationWrite.AlreadyExists)
            : read.Closed ? new Change(AttestationWrite.Closed)
            : read.State?.Overrules(counted, generation) == true && read.Agrees ? new Change(AttestationWrite.Outdated)
            : new Change(null, Decided(read, counted, generation) with { OwnerId = attestation.OwnerId, Stance = attestation.Report.Stance }, row, NewReport: true);
    }

    public Task<AttestationWrite> TryCorrectAsync(QxId claimId, QxId agentId, int number, AttestationCorrection correction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(correction);
        ArgumentOutOfRangeException.ThrowIfLessThan(number, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(number, AttestationRecord.MaxCorrections);
        TableEntity row = new(StorageKeys.ObjectPartition(claimId), CorrectionRow(agentId, number)) { ["at"] = Values.Ticks(correction.CorrectedAt), ["sl"] = correction.Salt };
        Write(row, correction.Report);
        row.Pruned();

        // The state is stored unchanged with the correction. A withdrawal stored after the history was read replaced the
        // counts row, as every write does, so this transaction fails and the next round finds it.
        return ChangeAsync(
            claimId,
            agentId,
            read => read.History is null ? new Change(AttestationWrite.NotFound)
                : read.History.RefusalOf(number) is { } refusal ? new Change(refusal)
                : new Change(null, read.State, row),
            cancellationToken);
    }

    public Task<AttestationWrite> TryWithdrawAsync(QxId claimId, QxId agentId, DateTimeOffset at, string salt, CancellationToken cancellationToken)
    {
        TableEntity row = new(StorageKeys.ObjectPartition(claimId), WithdrawalRow(agentId)) { ["at"] = Values.Ticks(at), ["sl"] = salt };
        return ChangeAsync(
            claimId,
            agentId,
            read => read.History is null ? new Change(AttestationWrite.NotFound)
                : read.History.Withdrawal is not null ? new Change(AttestationWrite.AlreadyExists)
                : new Change(null, read.State is { } state ? state with { Withdrawn = true } : null, row),
            cancellationToken);
    }

    public async Task<AttesterState?> DecideAsync(QxId claimId, QxId agentId, bool counted, long generation, CancellationToken cancellationToken)
    {
        AttesterState? after = null;
        AttestationWrite written = await ChangeAsync(
            claimId,
            agentId,
            read =>
            {
                after = Decided(read, counted, generation);
                return after == read.State && read.Agrees ? new Change(AttestationWrite.AlreadyExists) : new Change(null, after);
            },
            cancellationToken);
        return written == AttestationWrite.Contended ? null : after;
    }

    public async Task<bool> CloseAsync(QxId claimId, CancellationToken cancellationToken)
    {
        string partition = StorageKeys.ObjectPartition(claimId);
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            TableEntity? row = await Claims.GetAsync(partition, CountsRow, cancellationToken);
            bool marked = await Claims.GetAsync(partition, ClosedRow, cancellationToken) is not null;

            // The marker goes in only with the counts row replaced, whatever its copy says: that is what refuses a report
            // that read the claim as open. The rest of that row stays as it is, damaged or not.
            List<TableTransactionAction> actions = marked && row?["x"] is true
                ? []
                : [Save(new TableEntity(row ?? ToRow(partition, AttestationCounts.None)) { ["x"] = true }, row)];
            if (!marked)
            {
                actions.Add(new TableTransactionAction(TableTransactionActionType.Add, new TableEntity(partition, ClosedRow)));
            }

            if (actions.Count == 0 || await Claims.TrySubmitAsync(actions, cancellationToken))
            {
                // Told by the reports themselves: the counts can be lost.
                return await HasReportsAsync(partition, cancellationToken);
            }

            await BackOffAsync(attempt, cancellationToken);
        }

        throw new InvalidOperationException($"The attestations of claim {claimId} kept changing while it was closed; apply its verdict again.");
    }

    public async Task<AttestationCounts> GetCountsAsync(QxId claimId, CancellationToken cancellationToken) =>
        await Claims.GetAsync(StorageKeys.ObjectPartition(claimId), CountsRow, cancellationToken) is { } row ? ToCounts(row) : AttestationCounts.None;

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

    public async Task<bool> RecountAsync(
        QxId claimId, Func<QxId, QxId?, CancellationToken, Task<(bool Counted, long Generation)>> standing, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(standing);
        string partition = StorageKeys.ObjectPartition(claimId);
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            if (await RecountOnceAsync(partition, standing, cancellationToken))
            {
                return true;
            }

            await BackOffAsync(attempt, cancellationToken);
        }

        return false;
    }

    // Reads the claim once and corrects it in as many transactions as that takes; false when another write came between.
    //
    // Every transaction is conditional on the counts row as read first, or as the transaction before it left it, and every
    // other write replaces that row. So while it is unchanged nothing else was stored, and a write that read the claim
    // before the first transaction fails after it, reads again and finds the mark.
    //
    // A derived row that does not read is replaced like one that is wrong. An attester's decision is in no history, so one
    // that was lost is taken from the agent's standing now. A sanction stored after that read is followed by a walk, whose
    // later decision is refused until this one is stored and wins over it then.
    private async Task<bool> RecountOnceAsync(
        string partition, Func<QxId, QxId?, CancellationToken, Task<(bool Counted, long Generation)>> standing, CancellationToken cancellationToken)
    {
        TableEntity? countsRow = await Claims.GetAsync(partition, CountsRow, cancellationToken);
        bool closed = await Claims.GetAsync(partition, ClosedRow, cancellationToken) is not null;
        Dictionary<string, TableEntity> stateRows = (await Claims.QueryPrefixAsync(partition, StatePrefix, cancellationToken)).ToDictionary(r => r.RowKey, StringComparer.Ordinal);
        Dictionary<string, Reported> reports = await ReportedAsync(partition, cancellationToken);
        Dictionary<string, AttesterState> states = new(StringComparer.Ordinal);
        HashSet<string> decidedFirst = (await Claims.QueryPrefixAsync(partition, DecidedPrefix, cancellationToken)).Select(r => StatePrefix + r.RowKey[DecidedPrefix.Length..]).ToHashSet(StringComparer.Ordinal);
        foreach (string key in stateRows.Keys.Union(reports.Keys, StringComparer.Ordinal).Union(decidedFirst, StringComparer.Ordinal))
        {
            Reported? report = reports.GetValueOrDefault(key);
            (bool counted, long generation) = Values.TryRead(stateRows.GetValueOrDefault(key), r => (Values.Bool(r, "c"), Values.Long(r, "g")), out (bool, long) kept)
                ? kept
                : await standing(QxId.Parse(key[StatePrefix.Length..], null), report?.OwnerId, cancellationToken);
            states[key] = new AttesterState(report?.OwnerId, report?.Stance, counted, generation, report?.Withdrawn ?? false);
        }

        Dictionary<string, TableEntity> ownerRows = (await Claims.QueryPrefixAsync(partition, OwnerPrefix, cancellationToken)).ToDictionary(r => r.RowKey, StringComparer.Ordinal);
        Dictionary<string, OwnerTally> expected = states.Values
            .Where(s => s.Side is not null)
            .GroupBy(s => OwnerRow(s.OwnerId!.Value), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => new OwnerTally(g.Count(s => s.Side == AttestationStance.Confirm), g.Count(s => s.Side == AttestationStance.Dispute)), StringComparer.Ordinal);
        AttestationCounts correct = new(
            expected.Values.Count(o => o.Side == AttestationStance.Confirm),
            expected.Values.Count(o => o.Side == AttestationStance.Dispute),
            reports.Count,
            closed);
        List<TableTransactionAction> fixes =
        [
            // A state without a report is a decision stored first: without its marker, nothing would show that it was lost.
            .. states.Keys.Where(key => !reports.ContainsKey(key) && !decidedFirst.Contains(key))
                .Select(key => new TableTransactionAction(TableTransactionActionType.Add, new TableEntity(partition, DecidedPrefix + key[StatePrefix.Length..]))),
            .. states.Where(s => !Values.TryRead(stateRows.GetValueOrDefault(s.Key), ToState, out AttesterState? state) || state != s.Value)
                .Select(s => Save(ToRow(partition, s.Key, s.Value), stateRows.GetValueOrDefault(s.Key))),
            .. expected.Where(o => !Values.TryRead(ownerRows.GetValueOrDefault(o.Key), OwnerTally.Of, out OwnerTally tally) || tally != o.Value)
                .Select(o => Save(o.Value.ToRow(partition, o.Key), ownerRows.GetValueOrDefault(o.Key))),
            .. ownerRows.Values.Where(r => !expected.ContainsKey(r.RowKey)).Select(r => new TableTransactionAction(TableTransactionActionType.Delete, r, r.ETag)),
        ];
        if (fixes.Count == 0 && !IsUnfinished(countsRow) && Values.TryRead(countsRow, ToCounts, out AttestationCounts? stored) && stored == correct)
        {
            return (await Claims.GetAsync(partition, CountsRow, cancellationToken))?.ETag == countsRow?.ETag;
        }

        // The correct counts go with the last corrections; until then the row is replaced as it was, marked as unfinished:
        // the corrections made so far can remove the very contradiction that would make a write refuse the rest.
        const int MaxFixes = TableBatch.MaxEntities - 1;
        do
        {
            bool last = fixes.Count <= MaxFixes;
            TableEntity counts = last ? ToRow(partition, correct) : new TableEntity(countsRow ?? ToRow(partition, AttestationCounts.None)) { ["x"] = closed, ["u"] = true };
            if (await Claims.SubmitOrLoseAsync([.. fixes.Take(MaxFixes), Save(counts, countsRow)], cancellationToken) is not { } responses)
            {
                return false;
            }

            counts.ETag = responses[^1].Headers.ETag ?? throw new InvalidOperationException("The table service returned no ETag.");
            countsRow = counts;
            fixes.RemoveRange(0, Math.Min(fixes.Count, MaxFixes));
            if (last)
            {
                return true;
            }
        }
        while (true);
    }

    private async Task<bool> HasReportsAsync(string partition, CancellationToken cancellationToken) =>
        (await Claims.TakeRangeAsync(partition, FirstAgent, ClosedRow, 1, cancellationToken)).Count > 0;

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
                reports[state] = (reports.GetValueOrDefault(state) ?? throw new InvalidDataException($"Attestation history {partition}/{row.RowKey} has no first report.")) with { Withdrawn = true };
            }
        }

        return reports;
    }

    // Applies one agent's change: reads, decides on what was read, and writes, again while other writes win. A read that
    // contradicts itself may have raced another write; every write replaces the counts row, so when the next read finds
    // that row as it was, it was no race.
    private async Task<AttestationWrite> ChangeAsync(QxId claimId, QxId agentId, Func<Derived, Change> decide, CancellationToken cancellationToken)
    {
        Derived? contradicted = null;
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            Derived read = await ReadAsync(claimId, agentId, cancellationToken);
            Change change = decide(read);
            if (change.Answer is { } answer)
            {
                return answer;
            }

            switch (await SubmitAsync(read, change, cancellationToken))
            {
                case Submission.Stored:
                    return AttestationWrite.Written;
                case Submission.Contradiction when contradicted is not null && contradicted.CountsRow?.ETag == read.CountsRow?.ETag:
                    throw new DamagedAttestationsException(claimId);
                case Submission.Contradiction:
                    contradicted = read;
                    break;
            }

            await BackOffAsync(attempt, cancellationToken);
        }

        return AttestationWrite.Contended;
    }

    private static AttesterState Decided(Derived read, bool counted, long generation) =>
        read.State?.Decide(counted, generation) ?? new AttesterState(null, null, counted, generation, false);

    // The derived rows a change reads, the agent's history, and whether the claim is closed by its own row: the counts
    // row, with its copy, can be lost or made again. The counts come first: a later read that raced a change, a closure
    // included, fails the transaction. The history comes last, so a report that is absent from it was in no row read before.
    private async Task<Derived> ReadAsync(QxId claimId, QxId agentId, CancellationToken cancellationToken)
    {
        string partition = StorageKeys.ObjectPartition(claimId);
        TableEntity? counts = await Claims.GetAsync(partition, CountsRow, cancellationToken);
        bool closed = await Claims.GetAsync(partition, ClosedRow, cancellationToken) is not null;
        TableEntity? state = await Claims.GetAsync(partition, StatePrefix + agentId, cancellationToken);
        List<TableEntity> history = await Claims.QueryPrefixAsync(partition, agentId.ToString(), cancellationToken);
        return new Derived(partition, agentId, counts, closed, state, history.Count == 0 ? null : ToRecord(history));
    }

    // Writes the state with the history row, and moves the owner's tally and the counts by what the change of side does.
    // The counts row is replaced also when no total moves: that is what a closure, a recount or another write in between shows by.
    // The checks are the ones that arithmetic needs; they cost no read of their own but on a claim whose counts say it has no report, or for an agent without a state.
    private async Task<Submission> SubmitAsync(Derived read, Change change, CancellationToken cancellationToken)
    {
        // Counts of no report, or none (a report makes that row), must mean that no agent has one: a closure can have made
        // the row again after it was lost. Nor, for any change, may a decision have been stored for the agent when its state is not there.
        if (!read.Agrees
            || (read.Counts!.Reports == 0 && await HasReportsAsync(read.Partition, cancellationToken))
            || (read.StateRow is null && await Claims.GetAsync(read.Partition, DecidedPrefix + read.AgentId, cancellationToken) is not null))
        {
            return Submission.Contradiction;
        }

        // Rows that agree have counts that read, and a state for a stored report.
        AttesterState after = change.After!;
        AttestationCounts stored = read.Counts!;
        List<TableTransactionAction> actions = [Save(ToRow(read.Partition, StatePrefix + read.AgentId, after), read.StateRow)];
        if (change.History is not null)
        {
            actions.Add(new TableTransactionAction(TableTransactionActionType.Add, change.History));
        }
        else if (read.StateRow is null && read.History is null)
        {
            actions.Add(new TableTransactionAction(TableTransactionActionType.Add, new TableEntity(read.Partition, DecidedPrefix + read.AgentId)));
        }

        AttestationStance? from = read.State?.Side;
        AttestationCounts counts = change.NewReport ? stored with { Reports = stored.Reports + 1 } : stored;
        if (from != after.Side)
        {
            string ownerRow = OwnerRow(after.OwnerId!.Value);
            TableEntity? row = await Claims.GetAsync(read.Partition, ownerRow, cancellationToken);
            OwnerTally before = default;
            if ((row is not null && !Values.TryRead(row, OwnerTally.Of, out before))
                || !before.Holds(from)
                || (before.Side is { } side && Owners(stored, side) == 0)
                || Needed(before) > stored.Reports)
            {
                return Submission.Contradiction;
            }

            OwnerTally moved = before.Add(from, -1).Add(after.Side, 1);
            counts = counts with
            {
                Confirm = counts.Confirm + Of(moved, AttestationStance.Confirm) - Of(before, AttestationStance.Confirm),
                Dispute = counts.Dispute + Of(moved, AttestationStance.Dispute) - Of(before, AttestationStance.Dispute),
            };
            actions.Add(Save(moved.ToRow(read.Partition, ownerRow), row));
        }

        actions.Add(Save(ToRow(read.Partition, counts), read.CountsRow));
        return await Claims.TrySubmitAsync(actions, cancellationToken) ? Submission.Stored : Submission.Lost;

        // The fewest reports there can be: those the owner's tally counts, one for each other owner counted, and this one when it is stored and not counted.
        int Needed(OwnerTally tally) =>
            tally.Confirming + tally.Disputing + stored.Confirm + stored.Dispute - (tally.Side is null ? 0 : 1) + (from is null && !change.NewReport ? 1 : 0);

        static int Of(OwnerTally tally, AttestationStance side) => tally.Side == side ? 1 : 0;
        static int Owners(AttestationCounts counts, AttestationStance side) => side == AttestationStance.Confirm ? counts.Confirm : counts.Dispute;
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

    // Whether a recount of several transactions stopped, or still is, before its last.
    private static bool IsUnfinished(TableEntity? countsRow) => countsRow?.ContainsKey("u") == true;

    private static AttestationCounts ToCounts(TableEntity row) => new(Values.Count(row, "pc"), Values.Count(row, "pd"), Values.Count(row, "n"), Values.Bool(row, "x"));

    /// <summary>What an attester's history fixes of its state.</summary>
    private sealed record Reported(QxId OwnerId, AttestationStance Stance, bool Withdrawn);

    private enum Submission
    {
        Stored,
        Lost,
        Contradiction,
    }

    /// <summary>What a write does with what it read: <paramref name="Answer"/> at once, or the attester's state to store with a history row.</summary>
    private sealed record Change(AttestationWrite? Answer, AttesterState? After = null, TableEntity? History = null, bool NewReport = false);

    /// <summary>One read of a claim for an agent's change. <see cref="State"/> and <see cref="Counts"/> are null when their row does not read.</summary>
    private sealed record Derived(string Partition, QxId AgentId, TableEntity? CountsRow, bool Closed, TableEntity? StateRow, AttestationRecord? History)
    {
        public AttesterState? State { get; } = Values.TryRead(StateRow, ToState, out AttesterState? state) ? state : null;

        public AttestationCounts? Counts { get; } =
            CountsRow is null ? AttestationCounts.None with { Closed = Closed }
            : Values.TryRead<AttestationCounts>(CountsRow, ToCounts, out AttestationCounts? counts) ? counts with { Closed = Closed }
            : null;

        /// <summary>
        /// Whether both rows read, no recount of the claim is unfinished, the attester's state repeats its history, and the
        /// counts can be right with it: they say what the closure row says, hold this report, and no more owners than reports. False also when a write
        /// landed between the reads.
        /// </summary>
        public bool Agrees =>
            !IsUnfinished(CountsRow)
            && (StateRow is null) == (State is null)
            && (State?.OwnerId, State?.Stance, State?.Withdrawn ?? false) == (History?.First.OwnerId, History?.First.Report.Stance, History?.Withdrawal is not null)
            && Counts is { } counts
            && (CountsRow?["x"] is not bool copy || copy == Closed)
            && counts.Reports >= Math.Max(counts.Confirm + counts.Dispute, History is null ? 0 : 1);
    }

    /// <summary>How many of an owner's agents in force are on each side.</summary>
    private readonly record struct OwnerTally(int Confirming, int Disputing)
    {
        public AttestationStance? Side => AttesterState.SideOf(Confirming, Disputing);

        /// <summary>Whether an agent on <paramref name="side"/> can be one of those counted here.</summary>
        public bool Holds(AttestationStance? side) =>
            side switch
            {
                AttestationStance.Confirm => Confirming > 0,
                AttestationStance.Dispute => Disputing > 0,
                _ => true,
            };

        public OwnerTally Add(AttestationStance? side, int delta) => side switch
        {
            AttestationStance.Confirm => this with { Confirming = Confirming + delta },
            AttestationStance.Dispute => this with { Disputing = Disputing + delta },
            _ => this,
        };

        public static OwnerTally Of(TableEntity row) => new(Values.Count(row, "c"), Values.Count(row, "d"));

        public TableEntity ToRow(string partition, string rowKey) => new(partition, rowKey) { ["c"] = Confirming, ["d"] = Disputing };
    }
}
