// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="ILearningEvidenceStore"/> over the <c>Aggregates</c> table, one partition per learning (<c>le:{learning}</c>):
/// a <c>d:{retrospective}</c> decision per linked retrospective; per context a <c>t:{context}</c> tally, multiplicity rows
/// <c>m:{context}:{kind}:{key}</c> behind its distinct counts (supporting owners, instruments and periods, and all
/// owners), and counted lists <c>l:{context}:{s|c}:{inverted time}:{retrospective}</c>, newest first, whose first
/// supporting row is the newest support. A decision, its context's tally and the rows it moves change in one transaction
/// conditional on the decision and tally read, so every change to a context's figures goes through its tally's ETag.
/// </summary>
public sealed class AzureLearningEvidenceStore(StorageTables tables) : ILearningEvidenceStore
{
    private const int MaxAttempts = 8;

    // In a learning's partition: its tallies are complete (the rebuild recorded every link).
    private const string RebuiltRow = "rb";

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<AggregateWrite> ApplyAsync(EvidenceDecision decision, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(decision);
        string partition = Partition(decision.LearningId);
        string decisionKey = DecisionRow(decision.RetrospectiveId);
        for (int attempt = 1; ; attempt++)
        {
            TableEntity? storedRow = await _tables.Aggregates.GetAsync(partition, decisionKey, cancellationToken);
            EvidenceDecision? stored = storedRow is null ? null : ToDecision(storedRow, decision.LearningId);
            AggregateWrite result = stored is null ? AggregateWrite.Applied : EvidenceMerge.Decide(stored, decision);
            if (result != AggregateWrite.Applied)
            {
                return result;
            }

            List<TableTransactionAction> actions = [Save(ToRow(partition, decision), storedRow)];
            bool wasCounted = stored?.Counted == true;
            if (wasCounted != decision.Counted)
            {
                actions.AddRange(await MoveAsync(partition, decision, cancellationToken));
            }
            else if (stored is null && await _tables.Aggregates.GetAsync(partition, TallyRow(decision.ContextHash), cancellationToken) is null)
            {
                // The context's first evidence, not counted: its tally exists from now on, empty.
                actions.Add(new TableTransactionAction(TableTransactionActionType.Add, ToRow(partition, decision.ContextHash, LearningEvidenceTally.Empty)));
            }

            if (await _tables.Aggregates.TrySubmitAsync(actions, cancellationToken))
            {
                return AggregateWrite.Applied;
            }

            if (attempt >= MaxAttempts)
            {
                throw new InvalidOperationException($"The evidence of learning {decision.LearningId} kept changing; the decision is applied again by the next walk or rebuild.");
            }
        }
    }

    public async Task<EvidenceDecision?> GetDecisionAsync(QxId learningId, QxId retrospectiveId, CancellationToken cancellationToken) =>
        await _tables.Aggregates.GetAsync(Partition(learningId), DecisionRow(retrospectiveId), cancellationToken) is { } row
            ? ToDecision(row, learningId)
            : null;

    public async Task<LearningEvidenceTally?> GetTallyAsync(QxId learningId, string contextHash, DateTimeOffset asOf, CancellationToken cancellationToken)
    {
        string partition = Partition(learningId);
        for (int attempt = 1; ; attempt++)
        {
            if (await _tables.Aggregates.GetAsync(partition, TallyRow(contextHash), cancellationToken) is not { } row)
            {
                return null;
            }

            LearningEvidenceTally tally = ToTally(row);
            if (tally.NewestAt is not { } newest || newest <= asOf)
            {
                return tally;
            }

            // The rows subtracted are read after the tally: a decision applied in between would be subtracted from a
            // tally that does not count it yet. Every such change goes through the tally's ETag, so an unchanged tally
            // proves the rows read belong to it.
            LearningEvidenceTally eligible = await EligibleAsync(partition, contextHash, tally, asOf, cancellationToken);
            if ((await _tables.Aggregates.GetAsync(partition, TallyRow(contextHash), cancellationToken))?.ETag == row.ETag)
            {
                return eligible;
            }

            if (attempt >= MaxAttempts)
            {
                throw new InvalidOperationException($"The evidence of learning {learningId} kept changing while its tally was read; read it again.");
            }
        }
    }

    public async Task<LearningMark?> GetMarkAsync(QxId learningId, CancellationToken cancellationToken) =>
        await _tables.Aggregates.GetAsync(Partition(learningId), RebuiltRow, cancellationToken) is { } row
            ? new LearningMark(row.GetBoolean("ok") == true, row.GetInt64("e") ?? 0)
            : null;

    public async Task MarkInconsistentAsync(QxId learningId, DateTimeOffset at, CancellationToken cancellationToken)
    {
        string partition = Partition(learningId);
        for (int attempt = 1; ; attempt++)
        {
            TableEntity? row = await _tables.Aggregates.GetAsync(partition, RebuiltRow, cancellationToken);
            if (row?.GetBoolean("ok") == false && Values.OptionalTime(row, "t") >= at)
            {
                return;
            }

            if (await _tables.Aggregates.TrySubmitAsync([Save(new TableEntity(partition, RebuiltRow) { ["ok"] = false, ["t"] = Values.Ticks(at) }, row)], cancellationToken))
            {
                return;
            }

            ThrowIfExhausted(attempt, learningId);
        }
    }

    public async Task<bool> MarkConsistentAsync(QxId learningId, DateTimeOffset verifiedSince, long epoch, CancellationToken cancellationToken)
    {
        string partition = Partition(learningId);
        for (int attempt = 1; ; attempt++)
        {
            TableEntity? row = await _tables.Aggregates.GetAsync(partition, RebuiltRow, cancellationToken);
            if (row?.GetBoolean("ok") == false && (Values.OptionalTime(row, "t") ?? DateTimeOffset.MaxValue) >= verifiedSince)
            {
                return false;
            }

            if ((row?.GetBoolean("ok") == true && row.GetInt64("e") == epoch)
                || await _tables.Aggregates.TrySubmitAsync([Save(new TableEntity(partition, RebuiltRow) { ["ok"] = true, ["e"] = epoch }, row)], cancellationToken))
            {
                return true;
            }

            ThrowIfExhausted(attempt, learningId);
        }
    }

    private static void ThrowIfExhausted(int attempt, QxId learningId)
    {
        if (attempt >= MaxAttempts)
        {
            throw new InvalidOperationException($"The completeness mark of learning {learningId} kept changing; it is written again by the next rebuild.");
        }
    }

    public async Task<Page<string>> ListContextsAsync(QxId learningId, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<TableEntity> page = await _tables.Aggregates.QueryPageAsync(Partition(learningId), "t:", limit, continuationToken, cancellationToken);
        return new Page<string>([.. page.Items.Select(r => r.RowKey[2..])], page.ContinuationToken);
    }

    public async Task<Page<CountedEvidence>> ListCountedAsync(QxId learningId, string contextHash, EdgeType stance, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<TableEntity> page = await _tables.Aggregates.QueryPageAsync(Partition(learningId), ListPrefix(contextHash, stance == EdgeType.DerivedFrom), limit, continuationToken, cancellationToken);
        return new Page<CountedEvidence>([.. page.Items.Select(r => new CountedEvidence(Values.Id(r, "r"), Values.Time(r, "t")))], page.ContinuationToken);
    }

    // The actions that add the decision's evidence to its context's figures (or take it away when it stops counting),
    // computed from rows read now; the transaction is conditional on the tally, so a concurrent change fails it.
    private async Task<List<TableTransactionAction>> MoveAsync(string partition, EvidenceDecision decision, CancellationToken cancellationToken)
    {
        int delta = decision.Counted ? 1 : -1;
        string context = decision.ContextHash;
        TableEntity? tallyRow = await _tables.Aggregates.GetAsync(partition, TallyRow(context), cancellationToken);
        LearningEvidenceTally tally = tallyRow is null ? LearningEvidenceTally.Empty : ToTally(tallyRow);
        List<TableTransactionAction> actions = [];

        // Each distinct count moves when its key's multiplicity crosses zero.
        async Task<int> CountAsync(string kind, string key)
        {
            string rowKey = $"m:{context}:{kind}:{key}";
            TableEntity? row = await _tables.Aggregates.GetAsync(partition, rowKey, cancellationToken);
            int before = row?.GetInt32("n") ?? 0;
            int after = before + delta;
            actions.Add(after == 0
                ? new TableTransactionAction(TableTransactionActionType.Delete, row!, row!.ETag)
                : Save(new TableEntity(partition, rowKey) { ["n"] = after }, row));
            return (before == 0 ? 1 : 0) - (after == 0 ? 1 : 0);
        }

        string owner = decision.OwnerId.ToString();
        int owners = await CountAsync("ao", owner);
        int supportingOwners = 0, instruments = 0, periods = 0;
        if (decision.Supports)
        {
            supportingOwners = await CountAsync("so", owner);
            instruments = await CountAsync("si", StorageKeys.InstrumentPartition(decision.Instrument));
            periods = await CountAsync("sp", decision.Period.ToString(CultureInfo.InvariantCulture));
        }

        // The newest-first list row, and for support its row in the lapse index (latest lapse first), in the same
        // transaction as the tally.
        List<string> keys = [ListRow(decision)];
        if (decision.Supports)
        {
            keys.Add(LapseRow(decision));
        }

        foreach (string key in keys)
        {
            actions.Add(decision.Counted
                ? new TableTransactionAction(TableTransactionActionType.UpsertReplace, new TableEntity(partition, key)
                {
                    ["r"] = decision.RetrospectiveId.ToString(),
                    ["t"] = Values.Ticks(decision.At),
                })
                : new TableTransactionAction(TableTransactionActionType.Delete, new TableEntity(partition, key), Azure.ETag.All));
        }

        DateTimeOffset? lapses = tally.SupportLapsesAt;
        DateTimeOffset? newest = tally.NewestAt;
        DateTimeOffset lapse = LearningEvidenceTally.LapseOf(decision.At);
        if (decision.Counted)
        {
            newest = newest is { } n && n >= decision.At ? n : decision.At;
            lapses = !decision.Supports || (lapses is { } l && l >= lapse) ? lapses : lapse;
        }
        else
        {
            if (newest is not { } n || n <= decision.At)
            {
                newest = await NewestAsync(partition, context, decision.RetrospectiveId, cancellationToken);
            }

            if (decision.Supports && (lapses is not { } l || l <= lapse))
            {
                lapses = await LatestLapseAsync(partition, context, decision.RetrospectiveId, null, cancellationToken);
            }
        }

        LearningEvidenceTally updated = new(
            tally.Supporting + (decision.Supports ? delta : 0),
            tally.Contradicting + (decision.Supports ? 0 : delta),
            tally.SupportingOwners + supportingOwners,
            tally.SupportingInstruments + instruments,
            tally.SupportingPeriods + periods,
            tally.Owners + owners,
            lapses,
            newest);
        actions.Add(Save(ToRow(partition, context, updated), tallyRow));
        return actions;
    }

    // The newest counted evidence other than the retrospective being removed: the first rows of both lists.
    private async Task<DateTimeOffset?> NewestAsync(string partition, string context, QxId removed, CancellationToken cancellationToken)
    {
        DateTimeOffset? newest = null;
        foreach (bool supports in new[] { true, false })
        {
            Page<TableEntity> top = await _tables.Aggregates.QueryPageAsync(partition, ListPrefix(context, supports), 2, null, cancellationToken);
            if (top.Items.FirstOrDefault(r => Values.Id(r, "r") != removed) is { } next && (newest is null || Values.Time(next, "t") > newest))
            {
                newest = Values.Time(next, "t");
            }
        }

        return newest;
    }

    // The latest lapse among the counted supports dated at or before asOf (all when null), without the removed
    // retrospective: the first such row of the lapse index. Only the rows skipped (the removed one, and support dated
    // after asOf, which is clock skew between writers) are read before it, however many supports there are, and the
    // index is keyed by the lapse itself, so a support whose lapse the 29 February clamp moved before an older one's
    // is ordered by when it lapses.
    private async Task<DateTimeOffset?> LatestLapseAsync(string partition, string context, QxId? removed, DateTimeOffset? asOf, CancellationToken cancellationToken) =>
        await FirstAsync(partition, LapsePrefix(context), removed, asOf, cancellationToken) is { } row
            ? LearningEvidenceTally.LapseOf(Values.Time(row, "t"))
            : null;

    // The newest counted evidence of one list dated at or before asOf: its first such row.
    private async Task<DateTimeOffset?> NewestAtOrBeforeAsync(string partition, string prefix, DateTimeOffset asOf, CancellationToken cancellationToken) =>
        await FirstAsync(partition, prefix, null, asOf, cancellationToken) is { } row ? Values.Time(row, "t") : null;

    // The first row of an ordered prefix that is neither the removed retrospective nor dated after asOf.
    private async Task<TableEntity?> FirstAsync(string partition, string prefix, QxId? removed, DateTimeOffset? asOf, CancellationToken cancellationToken)
    {
        string? token = null;
        do
        {
            Page<TableEntity> page = await _tables.Aggregates.QueryPageAsync(partition, prefix, 10, token, cancellationToken);
            if (page.Items.FirstOrDefault(r => Values.Id(r, "r") != removed && (asOf is not { } cutoff || Values.Time(r, "t") <= cutoff)) is { } row)
            {
                return row;
            }

            token = page.ContinuationToken;
        }
        while (token is not null);
        return null;
    }

    // The tally without the counted evidence dated after asOf. That evidence is at the head of both newest-first lists
    // (clock skew between writers, so little of it); each distinct count drops by one for each key whose every
    // counted occurrence is among it, read from the key's multiplicity row.
    private async Task<LearningEvidenceTally> EligibleAsync(string partition, string context, LearningEvidenceTally tally, DateTimeOffset asOf, CancellationToken cancellationToken)
    {
        List<EvidenceDecision> future = [];
        foreach (bool supports in new[] { true, false })
        {
            string? token = null;
            bool past = false;
            do
            {
                Page<TableEntity> page = await _tables.Aggregates.QueryPageAsync(partition, ListPrefix(context, supports), 50, token, cancellationToken);
                foreach (TableEntity row in page.Items)
                {
                    if (Values.Time(row, "t") <= asOf)
                    {
                        past = true;
                        break;
                    }

                    QxId retrospective = Values.Id(row, "r");
                    TableEntity decision = await _tables.Aggregates.GetAsync(partition, DecisionRow(retrospective), cancellationToken)
                        ?? throw new InvalidDataException($"Counted evidence {retrospective} in {partition} has no decision row.");
                    future.Add(ToDecision(decision, QxId.Parse(partition[3..])));
                }

                token = past ? null : page.ContinuationToken;
            }
            while (token is not null);
        }

        List<EvidenceDecision> supporting = [.. future.Where(d => d.Supports)];
        async Task<int> DroppedAsync(string kind, IEnumerable<string> keys)
        {
            int dropped = 0;
            foreach (IGrouping<string, string> key in keys.GroupBy(k => k, StringComparer.Ordinal))
            {
                TableEntity? row = await _tables.Aggregates.GetAsync(partition, $"m:{context}:{kind}:{key.Key}", cancellationToken);
                dropped += (row?.GetInt32("n") ?? 0) <= key.Count() ? 1 : 0;
            }

            return dropped;
        }

        DateTimeOffset? lapses = tally.SupportLapsesAt;
        if (supporting.Count > 0)
        {
            lapses = await LatestLapseAsync(partition, context, null, asOf, cancellationToken);
        }

        DateTimeOffset? newest = null;
        foreach (bool supports in new[] { true, false })
        {
            if (await NewestAtOrBeforeAsync(partition, ListPrefix(context, supports), asOf, cancellationToken) is { } at && (newest is null || at > newest))
            {
                newest = at;
            }
        }

        return new LearningEvidenceTally(
            tally.Supporting - supporting.Count,
            tally.Contradicting - (future.Count - supporting.Count),
            tally.SupportingOwners - await DroppedAsync("so", supporting.Select(d => d.OwnerId.ToString())),
            tally.SupportingInstruments - await DroppedAsync("si", supporting.Select(d => StorageKeys.InstrumentPartition(d.Instrument))),
            tally.SupportingPeriods - await DroppedAsync("sp", supporting.Select(d => d.Period.ToString(CultureInfo.InvariantCulture))),
            tally.Owners - await DroppedAsync("ao", future.Select(d => d.OwnerId.ToString())),
            lapses,
            newest);
    }

    private static string Partition(QxId learningId) => $"le:{learningId}";

    private static string DecisionRow(QxId retrospectiveId) => $"d:{retrospectiveId}";

    private static string TallyRow(string contextHash) => $"t:{contextHash}";

    private static string ListPrefix(string contextHash, bool supports) => $"l:{contextHash}:{(supports ? 's' : 'c')}:";

    private static string LapsePrefix(string contextHash) => $"x:{contextHash}:";

    // Latest lapse first: keyed by the inverted lapse instant, then the retrospective.
    private static string LapseRow(EvidenceDecision decision) =>
        string.Create(CultureInfo.InvariantCulture, $"{LapsePrefix(decision.ContextHash)}{DateTimeOffset.MaxValue.UtcTicks - LearningEvidenceTally.LapseOf(decision.At).UtcTicks:D19}:{decision.RetrospectiveId}");

    private static string ListRow(EvidenceDecision decision) =>
        string.Create(CultureInfo.InvariantCulture, $"{ListPrefix(decision.ContextHash, decision.Supports)}{DateTimeOffset.MaxValue.UtcTicks - decision.At.UtcTicks:D19}:{decision.RetrospectiveId}");

    private static TableTransactionAction Save(TableEntity updated, TableEntity? read) =>
        read is null
            ? new TableTransactionAction(TableTransactionActionType.Add, updated)
            : new TableTransactionAction(TableTransactionActionType.UpdateReplace, updated, read.ETag);

    private static TableEntity ToRow(string partition, EvidenceDecision d) => new(partition, DecisionRow(d.RetrospectiveId))
    {
        ["cx"] = d.ContextHash,
        ["st"] = (int)d.Stance,
        ["o"] = d.OwnerId.ToString(),
        ["in"] = d.Instrument.ToString(),
        ["pd"] = d.Period,
        ["t"] = Values.Ticks(d.At),
        ["k"] = d.Counted,
        ["g"] = d.Generation,
    };

    private static EvidenceDecision ToDecision(TableEntity row, QxId learningId) => new(
        learningId,
        Values.String(row, "cx"),
        QxId.Parse(row.RowKey[2..]),
        (EdgeType)(row.GetInt32("st") ?? 0),
        Values.Id(row, "o"),
        Values.Instrument(row, "in"),
        row.GetInt32("pd") ?? 0,
        Values.Time(row, "t"),
        row.GetBoolean("k") == true,
        row.GetInt64("g") ?? 0);

    private static TableEntity ToRow(string partition, string contextHash, LearningEvidenceTally t) => new(partition, TallyRow(contextHash))
    {
        ["s"] = t.Supporting,
        ["c"] = t.Contradicting,
        ["so"] = t.SupportingOwners,
        ["si"] = t.SupportingInstruments,
        ["sp"] = t.SupportingPeriods,
        ["ao"] = t.Owners,
        ["sl"] = t.SupportLapsesAt is { } lapses ? Values.Ticks(lapses) : null,
        ["na"] = t.NewestAt is { } newest ? Values.Ticks(newest) : null,
    };

    private static LearningEvidenceTally ToTally(TableEntity row) => new(
        row.GetInt32("s") ?? 0,
        row.GetInt32("c") ?? 0,
        row.GetInt32("so") ?? 0,
        row.GetInt32("si") ?? 0,
        row.GetInt32("sp") ?? 0,
        row.GetInt32("ao") ?? 0,
        Values.OptionalTime(row, "sl"),
        Values.OptionalTime(row, "na"));
}
