// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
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

    // The most attesters one step of a recount corrects, so that it fits one transaction: each can need its state, its
    // marker, its owner's tally and the removal of a false tally, and the counts go with them.
    private const int MaxRecounted = (TableBatch.MaxEntities - 1) / 4;

    // The most pages in a row that may hold only history rows of nobody (above a thousand rows). No write makes one, so a
    // claim with more was damaged from outside, and reading on would keep the caller busy without an end.
    private const int MaxPagesOfNobody = 10;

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
                // Told by the counts, by the reports themselves or by a state stored with one: any of them can be lost.
                return (Values.TryRead(row, r => Values.Count(r, "n"), out int reports) && reports > 0)
                    || await HasReportsAsync(partition, cancellationToken)
                    || await AnyRowAsync(partition, StatePrefix, StorageKeys.PrefixEnd(StatePrefix), r => IsAgent(r.RowKey[StatePrefix.Length..]) && ShowsReport(r), cancellationToken);
            }

            await BackOffAsync(attempt, cancellationToken);
        }

        throw new InvalidOperationException($"The attestations of claim {claimId} kept changing while it was closed; apply its verdict again.");
    }

    public async Task<AttestationCounts> GetCountsAsync(QxId claimId, CancellationToken cancellationToken) =>
        await Claims.GetAsync(StorageKeys.ObjectPartition(claimId), CountsRow, cancellationToken) is { } row ? ToCounts(row) : AttestationCounts.None;

    public Task<AttestationRecord?> GetAsync(QxId claimId, QxId agentId, CancellationToken cancellationToken) =>
        HistoryAsync(StorageKeys.ObjectPartition(claimId), agentId, cancellationToken);

    // The report's key is a prefix of its corrections' and withdrawal's, so this reads that agent's rows only.
    // A sound history never fills the read. One that does is damaged and may be cut, so it is refused as it is: however many
    // rows it has, it keeps no walk from the agent's other claims for longer than one that does not read.
    private async Task<AttestationRecord?> HistoryAsync(string partition, QxId agentId, CancellationToken cancellationToken)
    {
        string agent = agentId.ToString();
        List<TableEntity> read = await TakeAsync(partition, agent, StorageKeys.PrefixEnd(agent), RowsPerRecord + 1, cancellationToken);
        if (read.Count > RowsPerRecord)
        {
            throw new InvalidDataException($"Attestation history {partition}/{agent} has rows too many.");
        }

        List<TableEntity> rows = [.. read.Where(r => AgentKey(r.RowKey) == agent)];
        return rows.Count == 0 ? null : ToRecord(rows);
    }

    public async Task<Page<StoredAttestation>> ListAsync(QxId claimId, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        string partition = StorageKeys.ObjectPartition(claimId);
        string scope = $"{partition}\nhistories";
        string? after = continuationToken is null ? null : Claims.ReadToken(scope, continuationToken);

        // The states come first: a report or a withdrawal is stored with its state, so what a state read here shows, and the
        // histories read after it do not, was lost. Such a history is listed too, as one that cannot be read.
        Dictionary<string, TableEntity> states = await DerivedAsync(partition, StatePrefix, after, limit, cancellationToken);
        (Dictionary<string, List<TableEntity>> histories, string? next) = await HistoriesAsync(partition, After(after), limit, cancellationToken);
        List<string> agents = Before(next, histories.Keys.Union(states.Keys, StringComparer.Ordinal));
        List<string> page = [.. agents.Take(limit)];
        return new Page<StoredAttestation>(
            [.. page.Select(a => ReadOrReport(a, histories.GetValueOrDefault(a), states.GetValueOrDefault(a))).OfType<StoredAttestation>()],
            next is not null || agents.Count > limit ? Claims.WriteToken(scope, page[^1]) : null);

        // Null for a state that shows no report.
        static StoredAttestation? ReadOrReport(string agent, List<TableEntity>? history, TableEntity? state)
        {
            if (history is null)
            {
                return IsAgent(agent) && ShowsReport(state) ? new StoredAttestation(agent, null, nameof(InvalidDataException)) : null;
            }

            try
            {
                AttestationRecord record = ToRecord(history);
                return record.Withdrawal is null && ShowsWithdrawal(state)
                    ? new StoredAttestation(agent, null, nameof(InvalidDataException))
                    : new StoredAttestation(agent, record);
            }
            catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException or FormatException or ArgumentException)
            {
                return new StoredAttestation(agent, null, exception.GetType().Name);
            }
        }
    }

    public async Task<Page<QxId>> ListByAgentAsync(QxId agentId, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<TableEntity> page = await _tables.AttestationsByAgent.QueryPageAsync(StorageKeys.ObjectPartition(agentId), null, limit, continuationToken, cancellationToken);
        return new Page<QxId>([.. page.Items.Select(r => ClaimOf(r.RowKey)).OfType<QxId>()], page.ContinuationToken);

        // From the key, which cannot be damaged as a property can, so no row keeps a ban from the agent's other claims. One
        // whose key names no claim is of none.
        static QxId? ClaimOf(string rowKey) => QxId.TryParse(rowKey[(rowKey.IndexOf(':', StringComparison.Ordinal) + 1)..], out QxId claim) ? claim : null;
    }

    public async Task<AttestationRecount?> RecountAsync(
        QxId claimId, int limit, Func<QxId, QxId?, CancellationToken, Task<(bool Counted, long Generation)>> standing, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(standing);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        string partition = StorageKeys.ObjectPartition(claimId);
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            if (await RecountStepAsync(partition, Math.Min(limit, MaxRecounted), standing, cancellationToken) is { } step)
            {
                return step;
            }

            await BackOffAsync(attempt, cancellationToken);
        }

        return null;
    }

    // One step, in one transaction; null when another write came between. A claim that one step can hold is corrected at
    // once. Any other is first marked as unfinished, then its tallies are removed, and then its attesters are counted from
    // nothing, a page at a time. Where that is stands in the counts row (Recounted), stored with what each page adds to the
    // tallies, so a step is counted once however often it is tried. Last, the tallies are gone through, a page at a time: they
    // must hold just the agents counted into them, as one that was lost in between looks like that of an owner not met yet.
    // The counts are taken from them, and stay as they were until that is done.
    //
    // Every transaction is conditional on the counts row as read, which every other write replaces. So while it is
    // unchanged nothing else was stored, and a write that read the claim before the mark fails after it, reads again and
    // finds the mark: only a closure comes between two steps.
    //
    // A derived row that does not read is replaced like one that is wrong. An attester's decision is in no history, so one
    // that was lost is taken from the agent's standing now. A sanction stored after that read is followed by a walk, whose
    // later decision is refused until this one is stored and wins over it then. A derived row whose key names no agent is
    // of nobody, and is removed.
    //
    // A report is stored once and with its state, so that one row was lost or damaged never undoes it. A report that is not
    // there or does not read counts as its attester's state says, and so does a withdrawal that is not there. The state
    // stays as it is, and with it the contradiction that refuses the agent any other report. Left out, the count would be
    // wrong; refused, no other attester of the claim could be repaired. When the state shows a report but neither reads,
    // the recount fails. A state that shows none, or only a marker, is a decision stored first, and is restored as one: that
    // a report was lost together with its state shows nowhere.
    private async Task<AttestationRecount?> RecountStepAsync(
        string partition, int size, Func<QxId, QxId?, CancellationToken, Task<(bool Counted, long Generation)>> standing, CancellationToken cancellationToken)
    {
        TableEntity? countsRow = await Claims.GetAsync(partition, CountsRow, cancellationToken);
        bool closed = await Claims.GetAsync(partition, ClosedRow, cancellationToken) is not null;
        bool begun = IsUnfinished(countsRow);
        Recounted? at = begun && Values.TryRead(countsRow, Recounted.Of, out Recounted? reached) ? reached : null;
        List<TableEntity> old = at is null ? await TakeAsync(partition, OwnerPrefix, StorageKeys.PrefixEnd(OwnerPrefix), size + 1, cancellationToken) : [];
        if (begun && old.Count > 0)
        {
            List<TableEntity> removed = [.. old.Take(size)];
            return await SaveStepAsync([.. removed.Select(Delete)], Unfinished(null), new AttestationRecount(removed.Count, null));
        }

        if (at?.Owner is not null)
        {
            return await CheckTalliesAsync(at);
        }

        (List<Attester> attesters, bool last) = old.Count > size ? ([], false) : await AttestersAsync(partition, at?.Agent.ToString(), size, cancellationToken);
        if (!begun && !last)
        {
            return await SaveStepAsync([], Unfinished(null), new AttestationRecount(0, null));
        }

        if (at is not null && attesters.Count == 0)
        {
            return await CheckTalliesAsync(at);
        }

        List<TableTransactionAction> fixes = [];
        List<AttesterState> states = [];
        QxId? reachedAgent = at?.Agent;
        foreach (Attester attester in attesters)
        {
            (string key, Reported? report, TableEntity? row, TableEntity? marker) = attester;
            if (!IsAgent(key))
            {
                fixes.AddRange(new[] { row, marker }.OfType<TableEntity>().Select(Delete));
                continue;
            }

            QxId agent = QxId.Parse(key, CultureInfo.InvariantCulture);
            reachedAgent = agent;
            (bool counted, long generation) = Values.TryRead(row, r => (Values.Bool(r, "c"), Values.Long(r, "g")), out (bool, long) kept)
                ? kept
                : await standing(agent, report?.OwnerId, cancellationToken);
            AttesterState state = new(report?.OwnerId, report?.Stance, counted, generation, report?.Withdrawn ?? false);
            states.Add(state);
            if (!Values.TryRead(row, ToState, out AttesterState? stored) || stored != state)
            {
                fixes.Add(Save(ToRow(partition, StatePrefix + agent, state), row));
            }

            // A state without a report is a decision stored first: without its marker, nothing would show that it was lost.
            if (report is null && marker is null)
            {
                fixes.Add(new TableTransactionAction(TableTransactionActionType.Add, new TableEntity(partition, DecidedPrefix + agent)));
            }
        }

        // The tallies: what the pages before this one counted, or, for a claim corrected at once, nothing yet.
        List<OwnerTally> tallies = [];
        Dictionary<string, TableEntity> falseTallies = old.ToDictionary(r => r.RowKey, StringComparer.Ordinal);
        foreach (IGrouping<string, AttesterState> owner in states.Where(s => s.Side is not null).GroupBy(s => OwnerRow(s.OwnerId!.Value), StringComparer.Ordinal))
        {
            TableEntity? row = begun ? await Claims.GetAsync(partition, owner.Key, cancellationToken) : falseTallies.GetValueOrDefault(owner.Key);
            falseTallies.Remove(owner.Key);
            bool reads = Values.TryRead(row, OwnerTally.Of, out OwnerTally stored);
            if (begun && row is not null && !reads)
            {
                // Damaged since a page before this one stored it.
                return await StartOverAsync();
            }

            OwnerTally after = owner.Aggregate(begun ? stored : default, (tally, s) => tally.Add(s.Side, 1));
            tallies.Add(after);
            if (!reads || stored != after)
            {
                fixes.Add(Save(after.ToRow(partition, owner.Key), row));
            }
        }

        int reports = attesters.Count(a => a.Report is not null);
        if (begun)
        {
            Recounted? to = reachedAgent is { } agentReached
                ? new Recounted(
                    agentReached,
                    (at?.Confirming ?? 0) + states.Count(s => s.Side == AttestationStance.Confirm),
                    (at?.Disputing ?? 0) + states.Count(s => s.Side == AttestationStance.Dispute),
                    (at?.Reports ?? 0) + reports,
                    states.Where(s => s.Side is not null).Aggregate(at?.Owners ?? 0, (sum, s) => unchecked(sum + Mark(s.OwnerId!.Value, s.Side!.Value))))
                : null;
            return to is null && last && attesters.Count == 0
                ? await SaveStepAsync(fixes, ToRow(partition, AttestationCounts.None with { Closed = closed }), new AttestationRecount(0, 0))
                : await SaveStepAsync(fixes, Unfinished(to), new AttestationRecount(attesters.Count, null));
        }

        fixes.AddRange(falseTallies.Values.Select(Delete));
        AttestationCounts correct = new(tallies.Sum(t => Counted(t, AttestationStance.Confirm)), tallies.Sum(t => Counted(t, AttestationStance.Dispute)), reports, closed);
        AttestationRecount done = new(attesters.Count, reports);
        bool never = countsRow is null && attesters.Count == 0 && correct == AttestationCounts.None;
        if (fixes.Count == 0 && (never || (Values.TryRead(countsRow, ToCounts, out AttestationCounts? counts) && counts == correct)))
        {
            // Nothing to correct. A claim that nobody ever reported on has no row at all, and gets none here.
            return (await Claims.GetAsync(partition, CountsRow, cancellationToken))?.ETag == countsRow?.ETag ? done : null;
        }

        return await SaveStepAsync(fixes, ToRow(partition, correct), done);

        // Takes a page of the tallies from the agents counted, and adds the owners it counts. More agents than were counted
        // leave less than none, which is as wrong at the end as some left over, and reads as no place before it.
        async Task<AttestationRecount?> CheckTalliesAsync(Recounted from)
        {
            string first = from.Owner is { } owner ? $"{OwnerRow(owner)}:" : OwnerPrefix;
            List<TableEntity> rows = await TakeAsync(partition, first, StorageKeys.PrefixEnd(OwnerPrefix), size + 1, cancellationToken);
            Recounted to = from;
            foreach (TableEntity row in rows.Take(size))
            {
                if (!QxId.TryParse(row.RowKey[OwnerPrefix.Length..], out QxId of) || OwnerRow(of) != row.RowKey
                    || !Values.TryRead(row, OwnerTally.Of, out OwnerTally tally))
                {
                    return await StartOverAsync();
                }

                to = to with
                {
                    Owner = of,
                    Confirming = to.Confirming - tally.Confirming,
                    Disputing = to.Disputing - tally.Disputing,
                    Owners = unchecked(to.Owners - (tally.Confirming * Mark(of, AttestationStance.Confirm)) - (tally.Disputing * Mark(of, AttestationStance.Dispute))),
                    Confirm = to.Confirm + Counted(tally, AttestationStance.Confirm),
                    Dispute = to.Dispute + Counted(tally, AttestationStance.Dispute),
                };
            }

            return rows.Count > size ? await SaveStepAsync([], Unfinished(to), new AttestationRecount(size, null))
                : (to.Confirming, to.Disputing, to.Owners) != (0, 0, 0L) ? await StartOverAsync()
                : await SaveStepAsync([], ToRow(partition, new AttestationCounts(to.Confirm, to.Dispute, to.Reports, closed)), new AttestationRecount(rows.Count, to.Reports));
        }

        Task<AttestationRecount?> StartOverAsync() => SaveStepAsync([], Unfinished(null), new AttestationRecount(0, null));

        // The counts row as it was, marked as unfinished: the corrections made so far can remove the very contradiction
        // that would make a write refuse the rest.
        TableEntity Unfinished(Recounted? to)
        {
            TableEntity row = new(countsRow ?? ToRow(partition, AttestationCounts.None)) { ["x"] = closed, ["u"] = true };
            Recounted.Write(row, to);
            return row;
        }

        async Task<AttestationRecount?> SaveStepAsync(List<TableTransactionAction> actions, TableEntity counts, AttestationRecount step) =>
            await Claims.TrySubmitAsync([.. actions, Save(counts, countsRow)], cancellationToken) ? step : null;
    }

    private static TableTransactionAction Delete(TableEntity row) => new(TableTransactionActionType.Delete, row, row.ETag);

    private static int Counted(OwnerTally tally, AttestationStance side) => tally.Side == side ? 1 : 0;

    // A number that stands for one agent of an owner on a side. Their sum tells whose agents were counted, which the
    // totals do not: one owner's tally that is too low and another's that is too high leave those as they were.
    private static long Mark(QxId owner, AttestationStance side) =>
        Number($"{owner}:{(side == AttestationStance.Confirm ? 'c' : 'd')}");

    private static long Number(string text) => BinaryPrimitives.ReadInt64BigEndian(SHA256.HashData(Encoding.ASCII.GetBytes(text)));

    // The next attesters after an agent in ID order, each with what its history and its state fix, its state row and its
    // marker; and whether they are the last. An attester has at least one of the three. Rows of history whose key names no
    // agent are of nobody: no write makes one, so they are passed over, up to a bound, and left for the listing to report.
    private async Task<(List<Attester> Page, bool Last)> AttestersAsync(string partition, string? after, int size, CancellationToken cancellationToken)
    {
        (Dictionary<string, List<TableEntity>> histories, string? next) = await HistoriesAsync(partition, After(after), size, cancellationToken);
        for (int page = 1; next is not null && !histories.Keys.Any(IsAgent); page++)
        {
            if (page > MaxPagesOfNobody)
            {
                throw new DamagedAttestationsException(QxId.Parse(partition, CultureInfo.InvariantCulture));
            }

            (histories, next) = await HistoriesAsync(partition, next, MaxRecounted, cancellationToken);
        }

        Dictionary<string, TableEntity> states = await DerivedAsync(partition, StatePrefix, after, size, cancellationToken);
        Dictionary<string, TableEntity> markers = await DerivedAsync(partition, DecidedPrefix, after, size, cancellationToken);
        List<string> agents = Before(next, histories.Keys.Where(IsAgent).Union(states.Keys, StringComparer.Ordinal).Union(markers.Keys, StringComparer.Ordinal));
        return ([.. agents.Take(size).Select(ToAttester)], next is null && agents.Count <= size);

        Attester ToAttester(string agent)
        {
            TableEntity? state = states.GetValueOrDefault(agent);
            return new Attester(agent, IsAgent(agent) ? Reported.Of(partition, agent, histories.GetValueOrDefault(agent) ?? [], state) : null, state, markers.GetValueOrDefault(agent));
        }
    }

    // Every range read goes through here: a full one is so many pages, and the service may cut it short a few times. One that
    // needs more is a storage fault, never a part taken for the whole, so no step reads on without an end.
    private Task<List<TableEntity>> TakeAsync(string partition, string from, string before, int max, CancellationToken cancellationToken) =>
        Claims.TakeRangeAsync(partition, from, before, max, cancellationToken, ((max - 1) / 1_000) + TablePaging.SearchPages);

    // The histories from a row key on, whole and in key order, by the agent in their keys: as many as the read holds, which
    // has room for the given number of them; and the row key from which nothing was read yet, null at the end. A history has
    // at most RowsPerRecord rows, but one that is damaged can have more. So the last one of a full read may be cut, and is
    // left for the next. When it is the only one it has too many rows, and the rest are passed over: only its withdrawal,
    // which sorts last, is looked up, as without it the report would seem to be in force.
    private async Task<(Dictionary<string, List<TableEntity>> Histories, string? Next)> HistoriesAsync(string partition, string from, int count, CancellationToken cancellationToken)
    {
        int max = (count * RowsPerRecord) + 1;
        List<TableEntity> rows = await TakeAsync(partition, from, ClosedRow, max, cancellationToken);
        Dictionary<string, List<TableEntity>> histories = rows.GroupBy(r => AgentKey(r.RowKey), StringComparer.Ordinal).ToDictionary(h => h.Key, h => h.ToList(), StringComparer.Ordinal);
        if (rows.Count < max)
        {
            return (histories, null);
        }

        string last = AgentKey(rows[^1].RowKey);
        if (histories.Count > 1)
        {
            histories.Remove(last);
            return (histories, last);
        }

        if (rows[^1].RowKey != last + WithdrawalSuffix && await Claims.GetAsync(partition, last + WithdrawalSuffix, cancellationToken) is { } withdrawal)
        {
            rows.Add(withdrawal);
        }

        return (new Dictionary<string, List<TableEntity>>(StringComparer.Ordinal) { [last] = rows }, After(last));
    }

    // The states or the markers after an agent, by the agent in their keys. One more than asked, so more behind them shows.
    private async Task<Dictionary<string, TableEntity>> DerivedAsync(string partition, string prefix, string? after, int count, CancellationToken cancellationToken) =>
        (await TakeAsync(partition, after is null ? prefix : $"{prefix}{after} ", StorageKeys.PrefixEnd(prefix), count + 1, cancellationToken))
            .ToDictionary(r => r.RowKey[prefix.Length..], StringComparer.Ordinal);

    // In key order, without those whose history was not read yet: what their other rows say cannot be judged without it.
    private static List<string> Before(string? next, IEnumerable<string> agents) =>
        [.. agents.Where(a => next is null || string.CompareOrdinal(a, next) < 0).Order(StringComparer.Ordinal)];

    // The agent's ID that starts the keys of its history. A foreign key that sorts between two of them goes with them, so
    // that each history is one range of keys. Any other key is of no agent, and stands for itself.
    private static string AgentKey(string rowKey) =>
        rowKey.Length > QxId.EncodedLength && rowKey[QxId.EncodedLength] <= ':' ? rowKey[..QxId.EncodedLength] : rowKey;

    // Where the histories after an agent's start: past every row of its own, and always past its first, so that every walk
    // comes to an end whatever the keys are.
    private static string After(string? agent) =>
        agent is null ? FirstAgent
        : AgentKey(agent) is { Length: QxId.EncodedLength } id ? StorageKeys.PrefixEnd($"{id}:")
        : $"{agent} ";

    private static bool IsAgent(string key) => QxId.TryParse(key, out QxId agent) && agent.ToString() == key;

    // Whether a state was stored with a report: one of a decision alone has neither owner nor stance, and no withdrawal.
    private static bool ShowsReport(TableEntity? state) => (state?["ow"] ?? state?["st"]) is not null || ShowsWithdrawal(state);

    private static bool ShowsWithdrawal(TableEntity? state) => state?["w"] is true;

    // Whether any agent's history has a row. Rows whose key names no agent are passed over; behind too many of them there
    // may be one, so the answer is that there is.
    private Task<bool> HasReportsAsync(string partition, CancellationToken cancellationToken) =>
        AnyRowAsync(partition, FirstAgent, ClosedRow, r => IsAgent(AgentKey(r.RowKey)), cancellationToken);

    // Whether a row of the range is one that is looked for, or may be behind more than MaxPagesOfNobody pages of others.
    private async Task<bool> AnyRowAsync(string partition, string from, string to, Func<TableEntity, bool> wanted, CancellationToken cancellationToken)
    {
        const int Rows = 100;
        for (int page = 0; page < MaxPagesOfNobody; page++)
        {
            List<TableEntity> rows = await TakeAsync(partition, from, to, Rows, cancellationToken);
            if (rows.Any(wanted))
            {
                return true;
            }

            if (rows.Count < Rows)
            {
                return false;
            }

            from = $"{rows[^1].RowKey} ";
        }

        return true;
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
        return new Derived(partition, agentId, counts, closed, state, await HistoryAsync(partition, agentId, cancellationToken));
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

    // A number that is no value of the enum is damage: as a stance it would count for no side and be scored as a dispute.
    private static TEnum Known<TEnum>(TableEntity row, string name)
        where TEnum : struct, Enum =>
        Values.Enum<TEnum>(row, name) is var value && Enum.IsDefined(value) ? value : throw Values.Malformed(row, name);

    private static AttestedReport ToReport(TableEntity row) => new(
        Known<AttestationStance>(row, "st"),
        row.GetInt64("ov") is { } value ? new MetricValue(value) : null,
        row.GetBoolean("ob"),
        Values.Time(row, "oa"),
        row.GetString("u"),
        row.GetInt64("rh") is { } high
            ? new AttestedRange(new MetricValue(high), new MetricValue(Values.Long(row, "rl")), Values.Time(row, "rf"), Values.Time(row, "rt"))
            : null,
        Known<AttestationSourceKind>(row, "sk"),
        Values.String(row, "sr"),
        Values.Time(row, "ra"));

    // One agent's rows in key order: the report, then its corrections from the first on, and its withdrawal. With any other
    // row, or one missing in between, it is not a history that was stored.
    private static AttestationRecord ToRecord(List<TableEntity> rows)
    {
        TableEntity first = rows[0];
        if (!IsAgent(first.RowKey))
        {
            throw new InvalidDataException($"Attestation history {first.PartitionKey}/{first.RowKey} has no first report.");
        }

        QxId agentId = QxId.Parse(first.RowKey, CultureInfo.InvariantCulture);
        List<TableEntity> corrected = [.. rows.Skip(1).TakeWhile((r, i) => i < AttestationRecord.MaxCorrections && r.RowKey == CorrectionRow(agentId, i + 1))];
        TableEntity? withdrawal = rows[^1].RowKey == WithdrawalRow(agentId) ? rows[^1] : null;
        if (rows.Count != 1 + corrected.Count + (withdrawal is null ? 0 : 1))
        {
            throw new InvalidDataException($"Attestation history {first.PartitionKey}/{first.RowKey} has rows too many or too few.");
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
            [.. corrected.Select(r => new AttestationCorrection(ToReport(r), Values.Time(r, "at"), Values.String(r, "sl")))];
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
        row.ContainsKey("st") ? Known<AttestationStance>(row, "st") : null,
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

    // Whether a recount of several steps stopped, or still is, before its last.
    private static bool IsUnfinished(TableEntity? countsRow) => countsRow?.ContainsKey("u") == true;

    private static AttestationCounts ToCounts(TableEntity row) => new(Values.Count(row, "pc"), Values.Count(row, "pd"), Values.Count(row, "n"), Values.Bool(row, "x"));

    /// <summary>What an attester's history fixes of its state.</summary>
    private sealed record Reported(QxId OwnerId, AttestationStance Stance, bool Withdrawn)
    {
        // Null for an agent without a report: it has no history, and its state shows none.
        public static Reported? Of(string partition, string agent, List<TableEntity> history, TableEntity? state)
        {
            if (history.Count == 0 && !ShowsReport(state))
            {
                return null;
            }

            bool withdrawn = history.Exists(r => r.RowKey == agent + WithdrawalSuffix) || ShowsWithdrawal(state);
            TableEntity? first = history.Find(r => r.RowKey == agent);
            return Values.TryRead<Reported>(first, Read, out Reported? reported) || Values.TryRead<Reported>(state, Read, out reported)
                ? reported
                : throw new InvalidDataException($"Attestation history {partition}/{agent} has no first report that reads, and no state that does.");

            // Both rows hold them in the same properties. Whether it was withdrawn shows by a row of its own, or by the state.
            Reported Read(TableEntity row) => new(Values.Id(row, "ow"), Known<AttestationStance>(row, "st"), withdrawn);
        }
    }

    /// <summary>One attester of a recount, by what its rows' keys say is its agent's ID.</summary>
    private sealed record Attester(string Key, Reported? Report, TableEntity? State, TableEntity? Marker);

    /// <summary>
    /// How far a recount of several steps is: every attester up to <paramref name="Agent"/> is counted, and, once there are
    /// no more, every tally up to <paramref name="Owner"/> checked. In the counts row beside the mark, and only there while
    /// the recount is unfinished.
    /// </summary>
    /// <param name="Agent">The last attester counted.</param>
    /// <param name="Confirming">The agents in force that confirm and were counted, less those of the tallies checked.</param>
    /// <param name="Disputing">The same for those that dispute.</param>
    /// <param name="Reports">The reports counted.</param>
    /// <param name="Owners">The sum of the marks (<see cref="Mark"/>) of the agents in force that were counted, less those of the tallies checked.</param>
    /// <param name="Owner">The owner of the last tally checked; null before the first.</param>
    /// <param name="Confirm">The owners that confirm, of the tallies checked.</param>
    /// <param name="Dispute">The owners that dispute, of the tallies checked.</param>
    private sealed record Recounted(QxId Agent, int Confirming, int Disputing, int Reports, long Owners, QxId? Owner = null, int Confirm = 0, int Dispute = 0)
    {
        // A place that is not an agent's or an owner's would end the recount too early, so it reads as none, like counts
        // that cannot be.
        public static Recounted Of(TableEntity row)
        {
            QxId? owner = Values.OptionalId(row, "uo");
            Recounted read = new(
                Values.Id(row, "ua"),
                Values.Count(row, "uc"),
                Values.Count(row, "ud"),
                Values.Count(row, "un"),
                Values.Long(row, "us"),
                owner,
                owner is null ? 0 : Values.Count(row, "upc"),
                owner is null ? 0 : Values.Count(row, "upd"));
            return read.Check != Values.Long(row, "uk") ? throw Values.Malformed(row, "uk")
                : read.Confirming + read.Disputing + read.Confirm + read.Dispute <= read.Reports ? read
                : throw Values.Malformed(row, "un");
        }

        // Ties the columns together. A place moved to another agent or owner that exists would read well on its own, and the
        // recount would pass over everyone between the two.
        private long Check => Number(string.Create(CultureInfo.InvariantCulture, $"{Agent}:{Confirming}:{Disputing}:{Reports}:{Owners}:{Owner}:{Confirm}:{Dispute}"));

        public static void Write(TableEntity row, Recounted? to)
        {
            bool checking = to?.Owner is not null;
            foreach ((string column, object? value) in new (string, object?)[]
            {
                ("ua", to?.Agent.ToString()), ("uc", to?.Confirming), ("ud", to?.Disputing), ("un", to?.Reports), ("us", to?.Owners), ("uk", to?.Check),
                ("uo", to?.Owner?.ToString()), ("upc", checking ? to!.Confirm : null), ("upd", checking ? to!.Dispute : null),
            })
            {
                row.Remove(column);
                if (value is not null)
                {
                    row[column] = value;
                }
            }
        }
    }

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
