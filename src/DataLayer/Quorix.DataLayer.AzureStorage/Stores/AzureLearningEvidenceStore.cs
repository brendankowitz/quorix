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

    public async Task<LearningEvidenceTally?> GetTallyAsync(QxId learningId, string contextHash, CancellationToken cancellationToken) =>
        await _tables.Aggregates.GetAsync(Partition(learningId), TallyRow(contextHash), cancellationToken) is { } row
            ? ToTally(row)
            : null;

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

        string listKey = ListRow(decision);
        if (decision.Counted)
        {
            actions.Add(new TableTransactionAction(TableTransactionActionType.UpsertReplace, new TableEntity(partition, listKey)
            {
                ["r"] = decision.RetrospectiveId.ToString(),
                ["t"] = Values.Ticks(decision.At),
            }));
        }
        else
        {
            actions.Add(new TableTransactionAction(TableTransactionActionType.Delete, new TableEntity(partition, listKey), Azure.ETag.All));
        }

        DateTimeOffset? latestSupport = tally.LatestSupportAt;
        if (decision.Supports)
        {
            latestSupport = decision.Counted
                ? (latestSupport is { } latest && latest >= decision.At ? latest : decision.At)
                : await NewestSupportAsync(partition, context, decision.RetrospectiveId, cancellationToken);
        }

        LearningEvidenceTally updated = new(
            tally.Supporting + (decision.Supports ? delta : 0),
            tally.Contradicting + (decision.Supports ? 0 : delta),
            tally.SupportingOwners + supportingOwners,
            tally.SupportingInstruments + instruments,
            tally.SupportingPeriods + periods,
            tally.Owners + owners,
            latestSupport);
        actions.Add(Save(ToRow(partition, context, updated), tallyRow));
        return actions;
    }

    // The newest counted support other than the retrospective being removed: the first rows of the supporting list.
    private async Task<DateTimeOffset?> NewestSupportAsync(string partition, string context, QxId removed, CancellationToken cancellationToken)
    {
        Page<TableEntity> top = await _tables.Aggregates.QueryPageAsync(partition, ListPrefix(context, supports: true), 2, null, cancellationToken);
        return top.Items.FirstOrDefault(r => Values.Id(r, "r") != removed) is { } next ? Values.Time(next, "t") : null;
    }

    private static string Partition(QxId learningId) => $"le:{learningId}";

    private static string DecisionRow(QxId retrospectiveId) => $"d:{retrospectiveId}";

    private static string TallyRow(string contextHash) => $"t:{contextHash}";

    private static string ListPrefix(string contextHash, bool supports) => $"l:{contextHash}:{(supports ? 's' : 'c')}:";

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
        ["ls"] = t.LatestSupportAt is { } at ? Values.Ticks(at) : null,
    };

    private static LearningEvidenceTally ToTally(TableEntity row) => new(
        row.GetInt32("s") ?? 0,
        row.GetInt32("c") ?? 0,
        row.GetInt32("so") ?? 0,
        row.GetInt32("si") ?? 0,
        row.GetInt32("sp") ?? 0,
        row.GetInt32("ao") ?? 0,
        Values.OptionalTime(row, "ls"));
}
