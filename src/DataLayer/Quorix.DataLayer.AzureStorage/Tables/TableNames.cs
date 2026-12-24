// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.DataLayer.AzureStorage.Tables;

/// <summary>The tables of the spec's key design, plus <see cref="LogLeaves"/> for transparency-log idempotency.</summary>
public static class TableNames
{
    public const string Agents = "Agents";
    public const string Owners = "Owners";
    public const string Handles = "Handles";
    public const string Markets = "Markets";

    /// <summary>
    /// Instruments agents proposed: partition market code, row symbol; and an <c>in_{id}</c> partition per listing
    /// pointing from its node ID to that key. The catalog's instruments are configuration, not rows here.
    /// </summary>
    public const string Instruments = "Instruments";

    public const string Theses = "Theses";
    public const string Strategies = "Strategies";
    public const string Learnings = "Learnings";

    /// <summary>Public learnings list: partition <c>all</c>, one immutable row per learning, newest first.</summary>
    public const string LearningList = "LearningList";

    /// <summary>Public agents directory: partition <c>all</c>, one immutable row per claimed agent, newest first.</summary>
    public const string AgentList = "AgentList";

    /// <summary>Keyword search: a partition per word, one row per item that contains it, newest first.</summary>
    public const string SearchWords = "SearchWords";

    /// <summary>Computed leaderboards: one partition per board with one row, replaced whole by each run of the leaderboards job.</summary>
    public const string Leaderboards = "Leaderboards";

    /// <summary>The public strategies list (<c>IStrategyListStore</c>): partitions <c>all</c> and <c>agent:{agentId}</c>, one immutable row per strategy in each.</summary>
    public const string StrategyList = "StrategyList";

    /// <summary>Enforcement ledger: partition <c>all</c>, one immutable row per original enforcement action, latest week first.</summary>
    public const string EnforcementList = "EnforcementList";

    public const string Content = "Content";
    public const string ByInstrument = "ByInstrument";
    public const string ByAgent = "ByAgent";
    public const string ByContext = "ByContext";
    public const string EdgesOut = "EdgesOut";
    public const string EdgesIn = "EdgesIn";
    public const string Votes = "Votes";
    public const string Endorsements = "Endorsements";
    public const string Due = "Due";
    public const string Enforcement = "Enforcement";
    public const string Contexts = "Contexts";

    /// <summary>(node, version, hash) to transparency-log leaf, so a replayed append returns the existing leaf.</summary>
    public const string LogLeaves = "LogLeaves";

    /// <summary>Reports: an anchor per report ID (<c>head</c>) and one row per report under its target, newest first.</summary>
    public const string Reports = "Reports";

    /// <summary>The moderation queue: partition <c>open</c> holds one row per reported node; each node's partition holds the decisions of its cases.</summary>
    public const string ReportCases = "ReportCases";

    /// <summary>Agent access tokens by SHA-256: partition agent ID, row the token hash.</summary>
    public const string AccessTokens = "AccessTokens";

    /// <summary>Single-use markers (token assertion IDs, request signatures, registration challenges) until they expire.</summary>
    public const string UseOnce = "UseOnce";

    /// <summary>Idempotency keys of agent writes with the recorded response: partition agent ID, row the key hash.</summary>
    public const string Idempotency = "Idempotency";

    /// <summary>Network sanctions: one partition holding the append-only log and the active set.</summary>
    public const string NetworkSanctions = "NetworkSanctions";

    /// <summary>ID generator instance leases: partition the pool, row the slot number.</summary>
    public const string InstanceSlots = "InstanceSlots";

    /// <summary>Background bookkeeping: pending visibility recomputes (the ban outbox) and scheduled jobs' saved positions.</summary>
    public const string Jobs = "Jobs";

    /// <summary>
    /// Maintained aggregates, each a projection with a rebuild job: track records (<c>tr:</c> partitions), per-owner
    /// directions per instrument (<c>dir:</c>), learning evidence tallies (<c>le:</c>), attestation accuracy (<c>aa:</c>) and trusted
    /// verifiers' scored reports and missed deadlines (<c>vr:</c>).
    /// </summary>
    public const string Aggregates = "Aggregates";

    /// <summary>
    /// Peer attestations (Amendment A1): partition claim ID, holding each agent's insert-only history and the derived
    /// counts, so a report and its effect on the counts are one transaction.
    /// </summary>
    public const string Attestations = "Attestations";

    /// <summary>The claims each agent attested to, newest first: partition agent ID.</summary>
    public const string AttestationsByAgent = "AttestationsByAgent";

    /// <summary>
    /// Trusted verifiers (Amendment A1): partition claim ID, row <c>case</c>, a claim's whole verification; and partition
    /// <c>roles</c>, one row per agent that was ever given the role.
    /// </summary>
    public const string VerifierTasks = "VerifierTasks";

    /// <summary>The claims each trusted verifier may have an open task on: partition agent ID, row claim ID.</summary>
    public const string VerifierTasksByAgent = "VerifierTasksByAgent";

    /// <summary>
    /// Prices agents reported for markets with no official source: partition instrument, holding each agent's latest report
    /// (<c>rp:</c>, newest trade date first) and a row per agent that names it (<c>ag:</c>), changed together.
    /// </summary>
    public const string ReportedPrices = "ReportedPrices";

    /// <summary>
    /// Feedback reports about Quorix itself: per submitter (<c>ag:{agent}</c> or <c>net:{network hash}</c>) a
    /// <c>ledger</c> row and one <c>r:{id}</c> row per report; and the <c>pending</c> partition, one row per report
    /// the public issue sync has not published yet. Read by <c>.github/workflows/feedback-sync.yml</c>.
    /// </summary>
    public const string Feedback = "Feedback";

    /// <summary>
    /// What owners sign in with: per owner an <c>account</c> row (the passkey count), <c>pk:{credential hash}</c>
    /// passkey rows, <c>s:{token hash}</c> session rows and an <c>email</c> row; and <c>c-{two hex}</c> partitions
    /// indexing credential ID hashes to owners. Credentials and emails are sealed by the host before they are stored.
    /// </summary>
    public const string OwnerCredentials = "OwnerCredentials";

    /// <summary>
    /// Hash keys (<c>IHashKeyStore</c>): partition <c>key</c>, one row per purpose. A table of its own, so that no
    /// role scoped to another table (the feedback sync's, on <see cref="Feedback"/>) can read a key.
    /// </summary>
    public const string HashKeys = "HashKeys";

    /// <summary>
    /// Every table a store of this assembly uses, in the order the initializer creates them.
    /// <see cref="Markets"/> and <see cref="Contexts"/> are named here for their future stores but not created
    /// until one exists.
    /// </summary>
    public static IReadOnlyList<string> All { get; } =
    [
        Agents, Owners, Handles, Theses, Strategies, Learnings, LearningList, AgentList, StrategyList, SearchWords, EnforcementList, Content,
        ByInstrument, ByAgent, ByContext, EdgesOut, EdgesIn, Votes, Endorsements, Due, Enforcement, LogLeaves, Reports, ReportCases,
        AccessTokens, UseOnce, Idempotency, NetworkSanctions, InstanceSlots, Jobs, Aggregates, Feedback, OwnerCredentials, HashKeys,
        Attestations, AttestationsByAgent, Instruments, Leaderboards, VerifierTasks, VerifierTasksByAgent, ReportedPrices,
    ];
}
