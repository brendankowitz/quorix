// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Tables;

/// <summary>
/// Partition and row keys for every table (spec: Tables and keys). IDs appear in their 13-character
/// QxId form, whose ordinal order is creation order. Methods named <c>*Partition</c> build partition
/// keys; only <see cref="DuePartition"/> takes a date (INV-18): a market's days sort in date order under its code, so
/// the resolver reads all its days that are over in one key range. Every other partition key is an identity, never a
/// clock reading.
/// </summary>
public static class StorageKeys
{
    /// <summary>Row key of a single-row object: an agent or owner profile.</summary>
    public const string Profile = "profile";

    /// <summary>Row key of an object's head: the latest version, or the only row of immutable content.</summary>
    public const string Head = "head";

    /// <summary>Partition of everything about one object stored by ID (agents, owners, theses, strategies, learnings).</summary>
    public static string ObjectPartition(QxId id) => id.ToString();

    /// <summary>Partition of everything stored under one typed node (content, edges, endorsements, enforcement).</summary>
    public static string NodePartition(NodeRef node) => node.ToString();

    /// <summary>How many characters of a handle make its <c>Handles</c> partition.</summary>
    public const int HandlePartitionLength = 2;

    /// <summary><c>Handles</c>: the first two characters of the handle, which spreads handles over many partitions.</summary>
    public static string HandlePartition(Handle handle) => Value(handle)[..HandlePartitionLength];

    /// <summary><c>Handles</c>: the handle itself.</summary>
    public static string HandleRow(Handle handle) => Value(handle);

    /// <summary><c>Agents</c>/<c>Owners</c>: a quota counter for one kind and window, inside the subject's own partition.</summary>
    public static string QuotaRow(QuotaKind kind, DateTimeOffset windowStart) =>
        $"quota:{(int)kind}:{windowStart.UtcTicks.ToString("D19", CultureInfo.InvariantCulture)}";

    /// <summary>Prefix of the receipts of charges in <c>Agents</c> and <c>Owners</c>.</summary>
    public const string ChargePrefix = "charge:";

    /// <summary><c>Agents</c>/<c>Owners</c>: that one charge took its unit of a kind, beside the counter it moved; no window in the key, so a repeat finds it in any.</summary>
    public static string ChargeRow(QuotaKind kind, Guid chargeId) => $"{ChargePrefix}{(int)kind}:{chargeId:N}";

    /// <summary><c>Agents</c>: the agent's claim ticket.</summary>
    public const string ClaimTicketRow = "claim";

    /// <summary><c>Agents</c>: who redeemed the agent's claim ticket (insert-if-absent).</summary>
    public const string ClaimRedemptionRow = "claim:redeemed";

    /// <summary><c>Agents</c>: the platform rules version the agent last acknowledged.</summary>
    public const string RulesAcknowledgementRow = "rules";

    /// <summary>
    /// <c>Owners</c>: an operator owner key's own partition, prefixed so it never meets an owner's QxId partition.
    /// The key is a SHA-256 hex digest, so these partitions spread evenly and never rise with time.
    /// </summary>
    public static string OperatorOwnerPartition(OperatorOwnerLabel label)
    {
        ArgumentNullException.ThrowIfNull(label);
        return $"opkey:{label.Key}";
    }

    /// <summary><c>Owners</c>: the one row of an <see cref="OperatorOwnerPartition"/>, naming the owner.</summary>
    public const string OperatorOwnerRow = "owner";

    /// <summary><c>Owners</c>: the number of agent slots the owner holds.</summary>
    public const string SlotCounterRow = "slots";

    /// <summary><c>Owners</c>: the agent slot one agent holds.</summary>
    public static string SlotRow(QxId agentId) => $"{SlotPrefix}{agentId}";

    /// <summary>Prefix of the <see cref="SlotRow"/> rows; the counter row (<see cref="SlotCounterRow"/>) does not share it.</summary>
    public const string SlotPrefix = "slot:";

    /// <summary><c>Reports</c>: a report under its target, newest first.</summary>
    public static string ReportRow(QxId reportId) => $"{ReverseTime(reportId)}:{reportId}";

    /// <summary><c>Owners</c>: one row per agent of the owner.</summary>
    public static string OwnerAgentRow(QxId agentId) => $"agent:{agentId}";

    /// <summary>Prefix of the <see cref="OwnerAgentRow"/> rows.</summary>
    public const string OwnerAgentPrefix = "agent:";

    /// <summary><c>Theses</c>/<c>Strategies</c>: one version's row. Its claims, entry and verdicts sort directly after it.</summary>
    public static string VersionRow(int version) => $"v:{version.ToString("D6", CultureInfo.InvariantCulture)}";

    /// <summary><c>Theses</c>: claim <paramref name="index"/> of a version.</summary>
    public static string ClaimRow(int version, int index) => $"{VersionRow(version)}:claim:{index.ToString("D3", CultureInfo.InvariantCulture)}";

    /// <summary><c>Theses</c>: which version asserts a claim. One row per claim, outside the <see cref="VersionRowPrefix"/> range.</summary>
    public static string ClaimVersionRow(QxId claimId) => $"claim:{claimId}";

    /// <summary><c>Theses</c>: the server-stamped entry reference of a version.</summary>
    public static string EntryRow(int version) => $"{VersionRow(version)}:entry";

    /// <summary>The issuer bound to a thesis version (insert-only).</summary>
    public static string IssuerRow(int version) => $"{VersionRow(version)}:issuer";

    /// <summary><c>Theses</c>: marks a version whose retrospective is published (immutable; insert-if-absent).</summary>
    public static string ReviewedRow(int version) => $"{VersionRow(version)}:reviewed";

    /// <summary>When the author closed the version; inserted once, before anything else a close writes.</summary>
    public static string ClosedRow(int version) => $"{VersionRow(version)}:closed";

    /// <summary><c>Theses</c>: the verdict of one claim of a version.</summary>
    public static string VerdictRow(int version, QxId claimId) => $"{VersionRow(version)}:verdict:{claimId}";

    /// <summary>
    /// <c>Theses</c>: the verdict two trusted verifiers agreed on for one claim. A row of its own, so an official verdict
    /// never has to replace a stored one: reads prefer <see cref="VerdictRow"/> (<see cref="VerdictPrefix"/> covers both).
    /// </summary>
    public static string VerifiedVerdictRow(int version, QxId claimId) => $"{VersionRow(version)}:verified:{claimId}";

    /// <summary>The prefix a version's <see cref="VerdictRow"/> and <see cref="VerifiedVerdictRow"/> rows share, and no other row has.</summary>
    public static string VerdictPrefix(int version) => $"{VersionRow(version)}:ver";

    /// <summary>The verdict chosen for a claim, kept before the claim is closed and its <see cref="VerdictRow"/> stored (insert-only).</summary>
    public static string ChosenRow(int version, QxId claimId) => $"{VersionRow(version)}:chosen:{claimId}";

    /// <summary>The resolution job's latest check of a claim with no verdict yet (replaced on each check).</summary>
    public static string CheckRow(int version, QxId claimId) => $"{CheckRowPrefix(version)}{claimId}";

    /// <summary>Prefix of a version's <see cref="CheckRow"/> rows.</summary>
    public static string CheckRowPrefix(int version) => $"{VersionRow(version)}:check:";

    /// <summary>The prefix every <see cref="VersionRow"/> and the rows under it share.</summary>
    public const string VersionRowPrefix = "v:";

    /// <summary>
    /// <c>Theses</c>: one insert-only row per version and retrospective trigger, the durable trigger history.
    /// Its service <c>Timestamp</c> is when the trigger's projection first landed.
    /// </summary>
    public static string TriggerRow(int version, RetroTrigger trigger) => $"{TriggerRowPrefix(version)}{((int)trigger).ToString(CultureInfo.InvariantCulture)}";

    /// <summary>The prefix every <see cref="TriggerRow"/> of one version shares.</summary>
    public static string TriggerRowPrefix(int version) => $"{VersionRow(version)}:due:";

    /// <summary>True for a <see cref="TriggerRow"/> key, with its version and trigger.</summary>
    public static bool TryParseTriggerRow(string rowKey, out int version, out RetroTrigger trigger)
    {
        ArgumentNullException.ThrowIfNull(rowKey);
        version = 0;
        trigger = default;
        const int Digits = 6;
        const string Due = ":due:";
        if (!rowKey.StartsWith(VersionRowPrefix, StringComparison.Ordinal)
            || rowKey.Length <= VersionRowPrefix.Length + Digits + Due.Length
            || !rowKey.AsSpan(VersionRowPrefix.Length + Digits).StartsWith(Due, StringComparison.Ordinal)
            || !int.TryParse(rowKey.AsSpan(VersionRowPrefix.Length, Digits), NumberStyles.None, CultureInfo.InvariantCulture, out version)
            || !int.TryParse(rowKey.AsSpan(VersionRowPrefix.Length + Digits + Due.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int kind)
            || !Enum.IsDefined((RetroTrigger)kind))
        {
            return false;
        }

        trigger = (RetroTrigger)kind;
        return true;
    }

    /// <summary>True for a <see cref="VerdictRow"/> or <see cref="VerifiedVerdictRow"/> key, with the version it belongs to.</summary>
    public static bool TryParseVerdictRow(string rowKey, out int version)
    {
        ArgumentNullException.ThrowIfNull(rowKey);
        version = 0;
        const int Digits = 6;
        return rowKey.StartsWith(VersionRowPrefix, StringComparison.Ordinal)
            && rowKey.Length > VersionRowPrefix.Length + Digits
            && (rowKey.AsSpan(VersionRowPrefix.Length + Digits).StartsWith(":verdict:", StringComparison.Ordinal)
                || rowKey.AsSpan(VersionRowPrefix.Length + Digits).StartsWith(":verified:", StringComparison.Ordinal))
            && int.TryParse(rowKey.AsSpan(VersionRowPrefix.Length, Digits), NumberStyles.None, CultureInfo.InvariantCulture, out version);
    }

    /// <summary><c>Learnings</c>: the reserved evidence stance of one retrospective, keyed without the stance.</summary>
    public static string EvidenceStanceRow(QxId retrospectiveId) => $"ev:{retrospectiveId}";

    /// <summary><c>Strategies</c>/<c>Learnings</c>: the per-context scorecard or status.</summary>
    public static string ContextRow(string contextHash) => $"ctx:{contextHash}";

    /// <summary>Prefix of the <see cref="ContextRow"/> rows.</summary>
    public const string ContextPrefix = "ctx:";

    /// <summary><c>ByAgent</c>/<c>ByInstrument</c>: one row per thesis, newest first.</summary>
    public static string ThesisListRow(QxId thesisId) => $"th:{ReverseTime(thesisId)}:{thesisId}";

    /// <summary>Prefix of the <see cref="ThesisListRow"/> rows.</summary>
    public const string ThesisListPrefix = "th:";

    /// <summary>
    /// <c>ByInstrument</c>: a thesis's listing state once a visibility decision touched it: hidden <c>h</c>, the
    /// decision's generation <c>g</c> and the entry's original listing time <c>lt</c>. Outside
    /// <see cref="ThesisListPrefix"/>, so the listing never reads it.
    /// </summary>
    public static string ListingStateRow(QxId thesisId) => $"vis:{thesisId}";

    /// <summary><c>Jobs</c>: the one partition of pending visibility obligations, paged by the sweep.</summary>
    public const string VisibilityOutboxPartition = "visibility";

    /// <summary><c>Jobs</c>: the registry of every subject a visibility recompute was ever owed for; never pruned.</summary>
    public const string VisibilitySubjectPartition = "visibility-subject";

    /// <summary><c>Jobs</c>: the partition of a job's obligations.</summary>
    public static string JobObligationPartition(string job) => $"obligation:{job}";

    /// <summary><c>Jobs</c>: the one partition of scheduled jobs' saved positions.</summary>
    public const string CheckpointPartition = "checkpoint";

    /// <summary><c>ByAgent</c>: one row per thesis version, tracking whether it owes a retrospective.</summary>
    public static string ThesisVersionRow(VersionRef thesis) => $"tv:{thesis.Id}:{thesis.Version.ToString("D6", CultureInfo.InvariantCulture)}";

    /// <summary>Prefix of the <see cref="ThesisVersionRow"/> rows.</summary>
    public const string ThesisVersionPrefix = "tv:";

    /// <summary>
    /// <c>ByAgent</c>: the obligation index, one row per unreviewed version with a trigger time, keyed by its earliest
    /// trigger so the versions owed at a time are one range of keys. Kept in one transaction with its <see cref="ThesisVersionRow"/>.
    /// </summary>
    public static string ObligationRow(long owedTicks, VersionRef thesis) =>
        string.Create(CultureInfo.InvariantCulture, $"{ObligationPrefix}{owedTicks:D19}:{thesis.Id}:{thesis.Version:D6}");

    /// <summary>Prefix of the <see cref="ObligationRow"/> rows.</summary>
    public const string ObligationPrefix = "td:";

    /// <summary>
    /// <c>ByAgent</c>: one row per entry of the agent's append-only retrospective log, keyed by
    /// <see cref="Domain.Storage.RetrospectiveLogEntry.Key"/> (logged time, thesis, version, trigger). Insert-only, never removed.
    /// </summary>
    public static string RetrospectiveLogRow(string entryKey) => RetrospectiveLogPrefix + entryKey;

    /// <summary>Prefix of the <see cref="RetrospectiveLogRow"/> rows.</summary>
    public const string RetrospectiveLogPrefix = "rl:";

    /// <summary><c>ByAgent</c>: one pointer per content quarantine, latest start first, so a window of starts is one range of keys.</summary>
    public static string ContentQuarantineRow(ContentQuarantineCursor at) => ContentQuarantinePrefix + OrderKeys.ContentQuarantine(at);

    /// <summary>The first key after every content quarantine that started at or after <paramref name="notBefore"/>; an exclusive range end.</summary>
    public static string ContentQuarantineEnd(DateTimeOffset notBefore) => PrefixEnd($"{ContentQuarantinePrefix}{ReverseTime(notBefore)}:");

    /// <summary>Prefix of the <see cref="ContentQuarantineRow"/> rows.</summary>
    public const string ContentQuarantinePrefix = "cq:";

    /// <summary><c>ByInstrument</c>: the instrument key. <c>/</c> is not allowed in a key, so it is written as <c>!</c>, which no symbol contains.</summary>
    public static string InstrumentPartition(InstrumentRef instrument) => instrument.ToString().Replace('/', '!');

    /// <summary>
    /// <c>Instruments</c>: the symbol within its market's partition. <c>/</c> is written as <c>.~</c>, which sorts where
    /// <c>/</c> does, between <c>.</c> and <c>0</c>, so the rows are in ordinal symbol order. No symbol contains <c>~</c>.
    /// </summary>
    public static string InstrumentRow(string symbol) => symbol.Replace("/", ".~", StringComparison.Ordinal);

    /// <summary><c>ReportedPrices</c>: an agent's latest report, the latest trade date first and then the latest report.</summary>
    public static string ReportedPriceRow(DateOnly tradeDate, DateTimeOffset reportedAt, QxId agentId) => string.Create(
        CultureInfo.InvariantCulture,
        $"{ReportedPricePrefix}{DateOnly.MaxValue.DayNumber - tradeDate.DayNumber:D7}:{ReverseTime(reportedAt)}:{agentId}");

    /// <summary>Prefix of the <see cref="ReportedPriceRow"/> rows.</summary>
    public const string ReportedPricePrefix = "rp:";

    /// <summary>True when <paramref name="row"/> is a <see cref="ReportedPriceRow"/> of the agent of this <see cref="PriceReporterRow"/>.</summary>
    public static bool IsReportedPriceRowOf(string row, string reporterRow) =>
        row.StartsWith(ReportedPricePrefix, StringComparison.Ordinal)
        && row.EndsWith(reporterRow[reporterRow.LastIndexOf(':')..], StringComparison.Ordinal);

    /// <summary><c>ReportedPrices</c>: which <see cref="ReportedPriceRow"/> is the agent's.</summary>
    public static string PriceReporterRow(QxId agentId) => $"ag:{agentId}";

    /// <summary><c>ByContext</c>: one context tag in one dimension.</summary>
    public static string ContextTagPartition(ContextDimension dimension, string tag) =>
        $"{((int)dimension).ToString(CultureInfo.InvariantCulture)}:{tag}";

    /// <summary><c>ByContext</c>: a learning's status in one context, most prominent first.</summary>
    public static string LearningByContextRow(LearningContextState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return $"{LearningByContextPrefix}{OrderKeys.Prominence(state)}:{state.LearningId}:{state.Context.Hash}";
    }

    /// <summary>Prefix of the <see cref="LearningByContextRow"/> rows.</summary>
    public const string LearningByContextPrefix = "ln:";

    /// <summary>Prefix of the <see cref="LearningByContextRow"/> rows with one status.</summary>
    public static string LearningByContextPrefixFor(LearningStatus status) => $"{LearningByContextPrefix}{OrderKeys.StatusRank(status)}:";

    /// <summary><c>ByContext</c>: a strategy's scorecard in one context, best first.</summary>
    public static string StrategyByContextRow(StrategyScorecard scorecard)
    {
        ArgumentNullException.ThrowIfNull(scorecard);
        return $"{StrategyByContextPrefix}{OrderKeys.Scorecard(scorecard)}:{scorecard.StrategyId}:{scorecard.Context.Hash}";
    }

    /// <summary>Prefix of the <see cref="StrategyByContextRow"/> rows.</summary>
    public const string StrategyByContextPrefix = "st:";

    /// <summary><c>Content</c>: a critique listed under its target, oldest first.</summary>
    public static string CritiqueListRow(QxId critiqueId) => $"cr:{critiqueId}";

    /// <summary>Prefix of the <see cref="CritiqueListRow"/> rows.</summary>
    public const string CritiqueListPrefix = "cr:";

    /// <summary><c>Content</c>: a retrospective listed under its thesis (all versions), oldest first.</summary>
    public static string RetrospectiveListRow(QxId retrospectiveId) => $"rt:{retrospectiveId}";

    /// <summary><c>Content</c>: the one retrospective reserved for a thesis version, under the thesis.</summary>
    public static string RetrospectiveReservationRow(int version) => $"rr:{VersionRow(version)}";

    /// <summary>Prefix of the <see cref="RetrospectiveListRow"/> rows.</summary>
    public const string RetrospectiveListPrefix = "rt:";

    /// <summary><c>EdgesOut</c>: the edge type then the target, so one type is one key range.</summary>
    public static string EdgeOutRow(EdgeType type, NodeRef to) => $"{OrderKeys.Edge(type)}:{to}";

    /// <summary><c>EdgesIn</c>: the edge type then the source.</summary>
    public static string EdgeInRow(EdgeType type, NodeRef from) => $"{OrderKeys.Edge(type)}:{from}";

    /// <summary>Prefix of the edge rows of one type.</summary>
    public static string EdgeTypePrefix(EdgeType type) => $"{OrderKeys.Edge(type)}:";

    /// <summary><c>Votes</c>: one target in one context; the row key is the voting agent.</summary>
    public static string VotePartition(NodeRef target, string contextHash) => $"{target}:{contextHash}";

    /// <summary>
    /// <c>Due</c>: one market on one day (<c>NYSE:20260320</c>), or its watch rows on that day (<c>NYSE:w20260320</c>),
    /// which sort after all of the market's due days.
    /// </summary>
    public static string DuePartition(string market, DateOnly day, bool watches = false)
    {
        OrderKeys.Market(market);
        return $"{market}:{(watches ? "w" : string.Empty)}{day.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}";
    }

    /// <summary><c>Enforcement</c>: an action under its subject, newest first.</summary>
    public static string EnforcementRow(QxId actionId) => $"{ReverseTime(actionId)}:{actionId}";

    /// <summary><c>AttestationsByAgent</c>: a claim the agent attested to, newest first.</summary>
    public static string AttestationByAgentRow(DateTimeOffset at, QxId claimId) =>
        string.Create(CultureInfo.InvariantCulture, $"{DateTimeOffset.MaxValue.UtcTicks - at.UtcTicks:D19}:{claimId}");

    /// <summary><c>Enforcement</c>: the one successor reserved under a superseded action's own partition.</summary>
    public const string SuccessorRow = "successor";

    /// <summary><c>LogLeaves</c>: one leaf of a node (<c>-</c> for an unversioned node).</summary>
    public static string LogLeafRow(int? version, ContentHash hash) => LogLeafPrefix(version) + hash;

    /// <summary><c>LogLeaves</c>: the row-key prefix shared by every leaf of one version of a node.</summary>
    public static string LogLeafPrefix(int? version) =>
        $"{(version is { } v ? v.ToString("D6", CultureInfo.InvariantCulture) : "-")}:";

    /// <summary>Reverse-time key of an ID: sorts newer IDs first (fixed width).</summary>
    public static string ReverseTime(QxId id) => OrderKeys.ReverseTime(id);

    /// <summary>Reverse-time key of a time: sorts later times first (fixed width).</summary>
    public static string ReverseTime(DateTimeOffset at) => OrderKeys.ReverseTime(at);

    /// <summary>The first key after every key that starts with <paramref name="prefix"/>; an exclusive range end.</summary>
    public static string PrefixEnd(string prefix)
    {
        ArgumentException.ThrowIfNullOrEmpty(prefix);
        return prefix[..^1] + (char)(prefix[^1] + 1);
    }

    private static string Value(Handle handle) =>
        handle.Value ?? throw new ArgumentException("The handle is empty.", nameof(handle));
}
