// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Network;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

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

    internal Dictionary<QxId, (Agent Agent, VersionToken Token)> Agents { get; } = [];

    internal Dictionary<QxId, (Owner Owner, VersionToken Token)> Owners { get; } = [];

    internal Dictionary<QxId, SortedDictionary<int, (Thesis Thesis, ContentHash Hash)>> Theses { get; } = [];

    internal Dictionary<VersionRef, PriceObservation> Entries { get; } = [];

    internal Dictionary<(VersionRef Thesis, QxId Claim), ClaimResolution> Resolutions { get; } = [];

    /// <summary>When each verdict was first recorded, by <see cref="Clock"/>; a replay never moves it.</summary>
    internal Dictionary<(VersionRef Thesis, QxId Claim), DateTimeOffset> ResolutionListedAt { get; } = [];

    internal Dictionary<VersionRef, DateTimeOffset> Exits { get; } = [];

    internal Dictionary<QxId, SortedDictionary<int, (Strategy Strategy, ContentHash Hash)>> Strategies { get; } = [];

    internal Dictionary<(QxId Strategy, string ContextHash), (StrategyScorecard Scorecard, VersionToken Token)> Scorecards { get; } = [];

    internal Dictionary<QxId, (Learning Learning, ContentHash Hash)> Learnings { get; } = [];

    internal Dictionary<(QxId Learning, string ContextHash), (LearningContextState State, VersionToken Token)> LearningStates { get; } = [];

    internal Dictionary<(QxId Learning, QxId Retrospective), EdgeType> EvidenceStances { get; } = [];

    internal Dictionary<QxId, (Critique Critique, ContentHash Hash)> Critiques { get; } = [];

    internal Dictionary<QxId, (Retrospective Retrospective, ContentHash Hash)> Retrospectives { get; } = [];

    internal Dictionary<(EdgeType Type, NodeRef From, NodeRef To), Edge> Edges { get; } = [];

    internal Dictionary<RelevanceVoteKey, (RelevanceVote Vote, VersionToken Token)> Votes { get; } = [];

    internal Dictionary<(NodeRef Target, QxId Agent), (Endorsement Endorsement, VersionToken Token)> Endorsements { get; } = [];

    internal Dictionary<(string Market, DateOnly Day, QxId Claim), DueClaim> Due { get; } = [];

    internal Dictionary<QxId, EnforcementAction> Enforcement { get; } = [];

    // Thesis version to the one retrospective reserved for it.
    internal Dictionary<VersionRef, Retrospective> RetrospectiveReservations { get; } = [];

    // Superseded action ID to its one successor.
    internal Dictionary<QxId, EnforcementAction> EnforcementSuccessors { get; } = [];

    internal Dictionary<(QuotaSubject Subject, QxId Id, QuotaKind Kind, DateTimeOffset WindowStart), int> Quotas { get; } = [];

    internal Dictionary<(NodeRef Node, int? Version, ContentHash Hash), TransparencyLogEntry> LogLeaves { get; } = [];

    internal Dictionary<(QxId Agent, ContentHash Token), AccessTokenRecord> AccessTokens { get; } = [];

    internal Dictionary<(UseOnceKind Kind, QxId? Agent, ContentHash Value), DateTimeOffset> UseOnce { get; } = [];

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

    /// <summary>
    /// Each claim's contribution to the agent's tally (instrument null) or to the agent's tally on an instrument.
    /// </summary>
    internal Dictionary<(InstrumentRef? Instrument, QxId Agent, VersionRef Thesis, QxId Claim), ClaimContribution> Contributions { get; } = [];

    /// <summary>
    /// The aggregate families that are authoritative. A new in-memory database is created empty by the process that
    /// writes to it, through the code that maintains the aggregates, so they are complete from the start and every family
    /// is ready; a reset (<see cref="IAggregateReadinessStore.BeginResetAsync"/>) closes them all.
    /// </summary>
    internal HashSet<AggregateFamily> ReadyFamilies { get; } = [.. Enum.GetValues<AggregateFamily>()];

    /// <summary>Bumped by every reset: a pass begun before it proves nothing.</summary>
    internal long ReadinessEpoch { get; set; }

    /// <summary>When the reset in progress began; null when none is.</summary>
    internal DateTimeOffset? ResetStartedAt { get; set; }

    /// <summary>True once the reset in progress cleared the aggregates; it may end only then.</summary>
    internal bool ResetCleared { get; set; }

    /// <summary>The rebuild pass that last recounted each track-record tally (<c>a:{agent}</c>, <c>i:{instrument}</c>), kept with the tallies.</summary>
    internal Dictionary<string, string> RecountPasses { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Each learning's completeness mark (<see cref="ILearningEvidenceStore.GetMarkAsync"/>): whether its tallies are
    /// verified complete, when a doubt was raised, and the reset epoch a consistent mark was written in.
    /// </summary>
    internal Dictionary<QxId, (bool Consistent, DateTimeOffset At, long Epoch)> RebuiltLearnings { get; } = [];

    /// <summary>Each rebuild job's pass in progress, with the reset epoch it began in.</summary>
    internal Dictionary<string, (RebuildPass Pass, long Epoch)> RebuildPasses { get; } = new(StringComparer.Ordinal);

    internal Dictionary<(string Pool, int Slot), (InstanceSlotLease Lease, VersionToken Token)> InstanceSlots { get; } = [];

    // Sanctions that may be in force: not lifted and not yet pruned after expiry.
    internal HashSet<QxId> ActiveNetworkSanctions { get; } = [];

    /// <summary>Lifted sanction ID to the ID of the lift that ended it.</summary>
    internal Dictionary<QxId, QxId> NetworkSanctionLifts { get; } = [];

    /// <summary>
    /// Drops every maintained aggregate (track-record tallies and their contribution rows, direction entries and
    /// learning evidence decisions and marks) and closes every family: what the aggregates reset leaves before its rebuild.
    /// </summary>
    public void ClearAggregates()
    {
        lock (Gate)
        {
            ClearAggregateRows();
            ReadyFamilies.Clear();
            RebuildPasses.Clear();
            ReadinessEpoch++;
        }
    }

    /// <summary>
    /// Closes every aggregate family without dropping any aggregate, as a deployment over legacy data starts: readers
    /// keep their legacy paths until a rebuild pass completes.
    /// </summary>
    public void CloseAggregates()
    {
        lock (Gate)
        {
            ReadyFamilies.Clear();
            RebuildPasses.Clear();
            RebuiltLearnings.Clear();
            ReadinessEpoch++;
        }
    }

    /// <summary>Drops every learning's completeness mark and nothing else, as a mark that was never written leaves it.</summary>
    public void ForgetLearningMarks()
    {
        lock (Gate)
        {
            RebuiltLearnings.Clear();
        }
    }

    // Every aggregate row. Call under the gate.
    internal void ClearAggregateRows()
    {
        AgentTallies.Clear();
        InstrumentAgentTallies.Clear();
        InstrumentTallies.Clear();
        Contributions.Clear();
        RecountPasses.Clear();
        Directions.Clear();
        EvidenceDecisions.Clear();
        RebuiltLearnings.Clear();
    }

    /// <summary>
    /// Drops the track-record tallies but keeps their contribution rows, as losing the Azure adapter's tally rows does:
    /// the case the rebuild's recount from the contribution rows repairs.
    /// </summary>
    public void ClearTrackRecordTallies()
    {
        lock (Gate)
        {
            AgentTallies.Clear();
            InstrumentAgentTallies.Clear();
            InstrumentTallies.Clear();
            RecountPasses.Clear();
        }
    }

    /// <summary>A new concurrency token. Call under <see cref="Gate"/>.</summary>
    internal VersionToken NextToken() => new((++_lastToken).ToString(CultureInfo.InvariantCulture));

    /// <summary>True when <paramref name="context"/> has <paramref name="tag"/> in <paramref name="dimension"/>.</summary>
    internal static bool HasTag(Context context, ContextDimension dimension, string tag) =>
        context[dimension].Contains(tag, StringComparer.Ordinal);
}
