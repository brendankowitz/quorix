// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;
using Quorix.Domain.Network;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;

namespace Quorix.DataLayer.InMemory;

/// <summary>
/// The shared state behind every in-memory store. One lock guards all of it, so each store operation is
/// atomic and linearizable, which is at least as strong as every contract in <c>Quorix.Domain.Storage</c>.
/// Share one instance between the stores of one logical storage account.
/// </summary>
public sealed class InMemoryDatabase
{
    private long _lastToken;

    /// <summary>A database whose listing times come from the system clock.</summary>
    public InMemoryDatabase()
        : this(TimeProvider.System)
    {
    }

    /// <summary>A database whose listing times (<see cref="Listed{T}.ListedAt"/>) come from <paramref name="clock"/>.</summary>
    public InMemoryDatabase(TimeProvider clock)
    {
        Clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    internal Lock Gate { get; } = new();

    internal TimeProvider Clock { get; }

    /// <summary>When each listed node (a critique, a thesis) was first listed. Written once, with the node's first write.</summary>
    internal Dictionary<QxId, DateTimeOffset> ListedAt { get; } = [];

    /// <summary>
    /// The durable retrospective trigger history (<see cref="IThesisStore.ListRetrospectiveTriggersAsync"/>): each
    /// version's triggers with their time and when they were first projected. Written once, never removed.
    /// </summary>
    internal Dictionary<(VersionRef Thesis, RetroTrigger Trigger), (DateTimeOffset At, DateTimeOffset VisibleAt)> Triggers { get; } = [];

    internal Dictionary<string, (QxId Agent, DateTimeOffset? UnclaimedUntil, VersionToken Token)> Handles { get; } = new(StringComparer.Ordinal);

    /// <summary>The applied instrument-listing decision and its generation per thesis (<see cref="IThesisStore.SetInstrumentListingVisibilityAsync"/>).</summary>
    internal Dictionary<QxId, (bool Hidden, long Generation)> ListingVisibility { get; } = [];

    /// <summary>Pending visibility obligations by key (<see cref="IVisibilityOutbox"/>).</summary>
    internal Dictionary<string, PendingVisibility> VisibilityOutbox { get; } = new(StringComparer.Ordinal);

    /// <summary>Every subject ever marked in the visibility outbox.</summary>
    internal HashSet<NodeRef> VisibilitySubjects { get; } = [];

    /// <summary>Scheduled jobs' saved positions (<see cref="IJobCheckpointStore"/>).</summary>
    internal Dictionary<string, (string? Position, VersionToken Token)> JobCheckpoints { get; } = new(StringComparer.Ordinal);

    /// <summary>Scheduled jobs' obligations by job and key (<see cref="IJobCheckpointStore.RecordObligationAsync"/>).</summary>
    internal Dictionary<(string Job, string Key), Versioned<string>> JobObligations { get; } = [];

    internal Dictionary<QxId, HashSet<QxId>> AgentSlots { get; } = [];

    internal Dictionary<QxId, AgentClaimTicket> ClaimTickets { get; } = [];

    internal Dictionary<QxId, AgentClaimRedemption> ClaimRedemptions { get; } = [];

    /// <summary>Operator owner keys (<see cref="IOwnerStore.BindOperatorOwnerAsync"/>) and the owner each is bound to.</summary>
    internal Dictionary<string, QxId> OperatorOwners { get; } = new(StringComparer.Ordinal);

    internal Dictionary<QxId, string> RulesAcknowledgements { get; } = [];

    internal Dictionary<QxId, ContentReport> Reports { get; } = [];

    /// <summary>Proposed instruments by canonical key, each written once.</summary>
    internal Dictionary<InstrumentRef, ProposedInstrument> Instruments { get; } = [];

    internal Dictionary<(InstrumentRef Instrument, QxId Agent), ReportedPrice> ReportedPrices { get; } = [];

    /// <summary>The key each proposal was for, by its node ID, whether or not it was the one listed.</summary>
    internal Dictionary<QxId, InstrumentRef> InstrumentProposals { get; } = [];

    internal Dictionary<NodeRef, ReportCase> OpenReportCases { get; } = [];

    /// <summary>True from the start: nothing is kept between runs, so no report is older than the queue.</summary>
    internal bool ReportCasesLinked { get; set; } = true;

    internal Dictionary<(NodeRef Target, QxId CaseId), ReportDecision> ReportDecisions { get; } = [];

    /// <summary>Hash keys by purpose (<see cref="IHashKeyStore"/>), each written once.</summary>
    internal Dictionary<HashKeyPurpose, byte[]> HashKeys { get; } = [];

    /// <summary>Feedback reports by submitter key (<see cref="FeedbackSubmitter.Key"/>), oldest first.</summary>
    internal Dictionary<string, List<FeedbackReport>> Feedback { get; } = new(StringComparer.Ordinal);

    internal Dictionary<QxId, (Agent Agent, VersionToken Token)> Agents { get; } = [];

    internal Dictionary<QxId, (Owner Owner, VersionToken Token)> Owners { get; } = [];

    internal Dictionary<QxId, SortedDictionary<int, (Thesis Thesis, ContentHash Hash)>> Theses { get; } = [];

    /// <summary>The first version of its thesis each claim is in, so finding it reads no version.</summary>
    internal Dictionary<(QxId Thesis, QxId Claim), int> ClaimVersions { get; } = [];

    internal Dictionary<VersionRef, StampedEntry> Entries { get; } = [];

    internal Dictionary<VersionRef, string> Issuers { get; } = [];

    internal Dictionary<(VersionRef Thesis, QxId Claim), ClaimResolution> Resolutions { get; } = [];

    /// <summary>The verdicts trusted verifiers agreed on, apart from the official ones; each with when it was first recorded.</summary>
    internal Dictionary<(VersionRef Thesis, QxId Claim), Listed<ClaimResolution>> VerifiedResolutions { get; } = [];

    internal Dictionary<(VersionRef Thesis, QxId Claim), ClaimResolution> ChosenResolutions { get; } = [];

    internal Dictionary<(VersionRef Thesis, QxId Claim), ClaimCheck> ClaimChecks { get; } = [];

    /// <summary>When each verdict was first recorded, by <see cref="Clock"/>; a replay never moves it.</summary>
    internal Dictionary<(VersionRef Thesis, QxId Claim), DateTimeOffset> ResolutionListedAt { get; } = [];

    internal Dictionary<VersionRef, DateTimeOffset> Exits { get; } = [];

    /// <summary>
    /// The places an unreviewed version's obligation was listed at before a late kill or exit moved it earlier, as the
    /// Azure index keeps them: each is listed too, with the current obligation, until the version is reviewed.
    /// </summary>
    internal HashSet<(VersionRef Thesis, DateTimeOffset OwedSince)> ObligationPointers { get; } = [];

    internal Dictionary<QxId, SortedDictionary<int, (Strategy Strategy, ContentHash Hash)>> Strategies { get; } = [];

    internal Dictionary<(QxId Strategy, string ContextHash), (StrategyScorecard Scorecard, VersionToken Token)> Scorecards { get; } = [];

    internal Dictionary<QxId, (Learning Learning, ContentHash Hash)> Learnings { get; } = [];

    internal Dictionary<(QxId Agent, string Key), ContentQuarantinePointer> ContentQuarantines { get; } = [];

    internal Dictionary<QxId, LearningListEntry> LearningList { get; } = [];

    internal HashSet<QxId> AgentList { get; } = [];

    internal Dictionary<string, SortedDictionary<string, SearchEntry>> SearchWords { get; } = new(StringComparer.Ordinal);

    /// <summary>The latest computed peer-score board.</summary>
    internal PeerLeaderboard? PeerLeaderboard { get; set; }

    /// <summary>Each listed strategy and its author.</summary>
    internal Dictionary<QxId, QxId> StrategyList { get; } = [];

    internal Dictionary<string, EnforcementListEntry> EnforcementList { get; } = [];

    internal Dictionary<(QxId Learning, string ContextHash), (LearningContextState State, VersionToken Token)> LearningStates { get; } = [];

    internal Dictionary<(QxId Learning, QxId Retrospective), EdgeType> EvidenceStances { get; } = [];

    internal Dictionary<QxId, (Critique Critique, ContentHash Hash)> Critiques { get; } = [];

    internal Dictionary<QxId, (Retrospective Retrospective, ContentHash Hash)> Retrospectives { get; } = [];

    internal Dictionary<(EdgeType Type, NodeRef From, NodeRef To), Edge> Edges { get; } = [];

    internal Dictionary<RelevanceVoteKey, (RelevanceVote Vote, VersionToken Token)> Votes { get; } = [];

    internal Dictionary<(NodeRef Target, QxId Agent), (Endorsement Endorsement, VersionToken Token)> Endorsements { get; } = [];

    internal Dictionary<(string Market, DateOnly Day, string Key), DueClaim> Due { get; } = [];

    internal Dictionary<QxId, RecordedEnforcementAction> Enforcement { get; } = [];

    // Thesis version to the one retrospective reserved for it.
    internal Dictionary<VersionRef, Retrospective> RetrospectiveReservations { get; } = [];

    // Superseded action ID to its one successor.
    internal Dictionary<QxId, EnforcementAction> EnforcementSuccessors { get; } = [];

    internal Dictionary<(QuotaSubject Subject, QxId Id, QuotaKind Kind, DateTimeOffset WindowStart), int> Quotas { get; } = [];

    // The end of the window each charge's unit was taken in.
    internal Dictionary<(QxId Agent, QuotaKind Kind, Guid Id), DateTimeOffset> QuotaCharges { get; } = [];

    internal Dictionary<(NodeRef Node, int? Version, ContentHash Hash), TransparencyLogEntry> LogLeaves { get; } = [];

    internal Dictionary<(QxId Agent, ContentHash Token), AccessTokenRecord> AccessTokens { get; } = [];

    internal Dictionary<(UseOnceKind Kind, QxId? Agent, ContentHash Value), DateTimeOffset> UseOnce { get; } = [];

    /// <summary>Owners' passkeys by credential ID hash, which is unique across owners.</summary>
    internal Dictionary<ContentHash, (OwnerPasskey Passkey, VersionToken Token)> OwnerPasskeys { get; } = [];

    /// <summary>The owner each credential ID hash was first stored for. Never removed: a credential ID stays its first owner's.</summary>
    internal Dictionary<ContentHash, QxId> OwnerCredentialIndex { get; } = [];

    internal Dictionary<(QxId Owner, ContentHash Token), OwnerSession> OwnerSessions { get; } = [];

    /// <summary>Each owner's session generation, once advanced.</summary>
    internal Dictionary<QxId, Guid> OwnerSessionGenerations { get; } = [];

    /// <summary>Owners' sealed contact emails.</summary>
    internal Dictionary<QxId, string> OwnerEmails { get; } = [];

    /// <summary>The latest moderator role change applied for each owner; a revocation stays, as the record of its order.</summary>
    internal Dictionary<QxId, ModeratorRoleChange> Moderators { get; } = [];

    internal Dictionary<(QxId Agent, ContentHash Key), (IdempotencyRecord Record, VersionToken Token)> Idempotency { get; } = [];

    internal Dictionary<QxId, NetworkSanction> NetworkSanctions { get; } = [];

    /// <summary>Each agent's resolution tally (track record).</summary>
    internal Dictionary<QxId, ResolutionTally> AgentTallies { get; } = [];

    /// <summary>Each agent's resolution tally on one instrument, with the visibility decision applied to it.</summary>
    internal Dictionary<(InstrumentRef Instrument, QxId Agent), (ResolutionTally Tally, bool Hidden, long Generation)> InstrumentAgentTallies { get; } = [];

    /// <summary>Each instrument's resolution tally over the agents shown there.</summary>
    internal Dictionary<InstrumentRef, ResolutionTally> InstrumentTallies { get; } = [];

    /// <summary>Each thesis's direction entry on its instrument (the per-owner direction summary).</summary>
    internal Dictionary<(InstrumentRef Instrument, QxId Thesis), DirectionEntry> Directions { get; } = [];

    /// <summary>Each linked retrospective's evidence decision, by learning and retrospective.</summary>
    internal Dictionary<(QxId Learning, QxId Retrospective), EvidenceDecision> EvidenceDecisions { get; } = [];

    /// <summary>Each attester's history on a claim (<see cref="IAttestationStore"/>).</summary>
    internal Dictionary<(QxId Claim, QxId Agent), AttestationRecord> Attestations { get; } = [];

    /// <summary>What is derived about each attester of a claim, the input of the counts.</summary>
    internal Dictionary<(QxId Claim, QxId Agent), AttesterState> AttesterStates { get; } = [];

    /// <summary>The last attester counted by each recount of a claim that is not finished.</summary>
    internal Dictionary<QxId, QxId> RecountedTo { get; } = [];

    /// <summary>Claims an official result closed to attestations.</summary>
    internal HashSet<QxId> ClosedClaims { get; } = [];

    /// <summary>Claims listed under each agent, a report landed or not.</summary>
    internal HashSet<(QxId Agent, DateTimeOffset At, QxId Claim)> AttestationsByAgent { get; } = [];

    /// <summary>Each scored attestation: whether it was right.</summary>
    internal Dictionary<(QxId Agent, QxId Claim), bool> AttestationScores { get; } = [];

    /// <summary>Trusted verifier roles, revoked ones included (<see cref="IVerifierStore"/>).</summary>
    internal Dictionary<QxId, Versioned<VerifierRole>> VerifierRoles { get; } = [];

    /// <summary>Each claim's verification by trusted verifiers.</summary>
    internal Dictionary<QxId, Versioned<VerifierCase>> VerifierCases { get; } = [];

    /// <summary>Claims listed under each verifier, with an open task on them or not.</summary>
    internal HashSet<(QxId Agent, QxId Claim)> VerifierTasks { get; } = [];

    /// <summary>Verifiers' scored reports and missed deadlines, by what names a mark; the value is whether the report was right.</summary>
    internal Dictionary<(QxId Agent, bool Scored, DateTimeOffset At, QxId Claim), bool> VerifierMarks { get; } = [];

    /// <summary>
    /// Each claim's contribution to the agent's tally (instrument null) or to the agent's tally on an instrument.
    /// </summary>
    internal Dictionary<(InstrumentRef? Instrument, QxId Agent, VersionRef Thesis, QxId Claim), ClaimContribution> Contributions { get; } = [];

    /// <summary>True while publishing is paused for maintenance (<see cref="IMaintenanceStore"/>).</summary>
    internal string? PublishingPause { get; set; }

    /// <summary>The aggregates rebuild lease: its holder and expiry.</summary>
    internal (string Owner, DateTimeOffset Until)? RebuildLease { get; set; }

    internal Dictionary<(string Pool, int Slot), (InstanceSlotLease Lease, VersionToken Token)> InstanceSlots { get; } = [];

    // Sanctions that may be in force: not lifted and not yet pruned after expiry.
    internal HashSet<QxId> ActiveNetworkSanctions { get; } = [];

    /// <summary>Lifted sanction ID to the ID of the lift that ended it.</summary>
    internal Dictionary<QxId, QxId> NetworkSanctionLifts { get; } = [];

    // Every aggregate row. Call under the gate.
    internal int AggregateRowCount =>
        AgentTallies.Count + InstrumentAgentTallies.Count + InstrumentTallies.Count + Contributions.Count + Directions.Count + EvidenceDecisions.Count + AttestationScores.Count + VerifierMarks.Count;

    internal int ClearAggregateRows(int max)
    {
        int deleted = 0;
        deleted += Take(AgentTallies, max - deleted);
        deleted += Take(InstrumentAgentTallies, max - deleted);
        deleted += Take(InstrumentTallies, max - deleted);
        deleted += Take(Contributions, max - deleted);
        deleted += Take(Directions, max - deleted);
        deleted += Take(EvidenceDecisions, max - deleted);
        deleted += Take(AttestationScores, max - deleted);
        deleted += Take(VerifierMarks, max - deleted);
        return deleted;

        static int Take<TKey, TValue>(Dictionary<TKey, TValue> rows, int wanted)
            where TKey : notnull
        {
            TKey[] keys = [.. rows.Keys.Take(Math.Max(wanted, 0))];
            foreach (TKey key in keys)
            {
                rows.Remove(key);
            }

            return keys.Length;
        }
    }

    /// <summary>A new concurrency token. Call under <see cref="Gate"/>.</summary>
    internal VersionToken NextToken() => new((++_lastToken).ToString(CultureInfo.InvariantCulture));

    /// <summary>True when <paramref name="context"/> has <paramref name="tag"/> in <paramref name="dimension"/>.</summary>
    internal static bool HasTag(Context context, ContextDimension dimension, string tag) =>
        context[dimension].Contains(tag, StringComparer.Ordinal);
}
