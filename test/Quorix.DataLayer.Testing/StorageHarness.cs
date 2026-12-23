// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing;

/// <summary>Every store of one storage implementation, as the contract suites see them.</summary>
public sealed class StorageHarness : IAsyncDisposable
{
    public required IAgentStore Agents { get; init; }

    public required IOwnerStore Owners { get; init; }

    public required IThesisStore Theses { get; init; }

    public required IStrategyStore Strategies { get; init; }

    public required ILearningStore Learnings { get; init; }

    public required ILearningListStore LearningList { get; init; }

    public required IEnforcementListStore EnforcementList { get; init; }

    public required IAgentListStore AgentList { get; init; }

    public required ISearchWordStore SearchWords { get; init; }

    public required ILeaderboardStore Leaderboards { get; init; }

    public required IStrategyListStore StrategyList { get; init; }

    public required IContentStore Content { get; init; }

    public required IEdgeStore Edges { get; init; }

    public required IVoteStore Votes { get; init; }

    public required IEndorsementStore Endorsements { get; init; }

    public required IDueClaimStore Due { get; init; }

    public required IEnforcementStore Enforcement { get; init; }

    public required IContentQuarantineStore ContentQuarantines { get; init; }

    public required IQuotaStore Quotas { get; init; }

    public required ITransparencyLog Log { get; init; }

    public required IAgentClaimStore AgentClaims { get; init; }

    public required IRulesAcknowledgementStore RulesAcknowledgements { get; init; }

    public required IReportStore Reports { get; init; }

    public required IInstrumentStore Instruments { get; init; }

    public required IReportedPriceStore ReportedPrices { get; init; }

    public required IReportCaseStore ReportCases { get; init; }

    public required IFeedbackStore Feedback { get; init; }

    public required IHashKeyStore HashKeys { get; init; }

    public required IAccessTokenStore AccessTokens { get; init; }

    public required IOwnerCredentialStore OwnerCredentials { get; init; }

    public required IModeratorStore Moderators { get; init; }

    public required IUseOnceStore UseOnce { get; init; }

    public required IIdempotencyStore Idempotency { get; init; }

    public required INetworkSanctionStore NetworkSanctions { get; init; }

    public required IInstanceSlotStore InstanceSlots { get; init; }

    public required IVisibilityOutbox VisibilityOutbox { get; init; }

    public required IJobCheckpointStore JobCheckpoints { get; init; }

    public required ITrackRecordStore TrackRecords { get; init; }

    public required IDirectionStore Directions { get; init; }

    public required ILearningEvidenceStore LearningEvidence { get; init; }

    public required IAttestationStore Attestations { get; init; }

    public required IAttestationAccuracyStore AttestationAccuracy { get; init; }

    public required IVerifierStore Verifiers { get; init; }

    public required IVerifierRecordStore VerifierRecords { get; init; }

    public required IMaintenanceStore Maintenance { get; init; }

    /// <summary>A queue used by this test only, poisoning after <see cref="QueueMaxDequeueCount"/> deliveries.</summary>
    public required IAcceptedQueue Accepted { get; init; }

    /// <summary>A visibility queue used by this test only, poisoning after <see cref="QueueMaxDequeueCount"/> deliveries.</summary>
    public required IVisibilityQueue Visibility { get; init; }

    /// <summary>Deliveries after which <see cref="Accepted"/> poisons a message.</summary>
    public required int QueueMaxDequeueCount { get; init; }

    /// <summary>Lets at least <c>duration</c> pass for queue visibility (a fake clock, or a real wait).</summary>
    public required Func<TimeSpan, Task> AdvanceAsync { get; init; }

    /// <summary>
    /// Stores an open report case as the build before cases knew their reports wrote it: its ID, target and time only.
    /// </summary>
    public required Func<NodeRef, QxId, DateTimeOffset, Task> OpenEarlierReportCaseAsync { get; init; }

    /// <summary>Releases per-test resources such as the queue.</summary>
    public Func<ValueTask> Cleanup { get; init; } = static () => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => Cleanup();
}
