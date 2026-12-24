// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Microsoft.Extensions.Time.Testing;
using Quorix.DataLayer.InMemory.Queues;
using Quorix.DataLayer.InMemory.Stores;
using Quorix.DataLayer.Testing;

namespace Quorix.DataLayer.InMemory.Tests;

/// <summary>A fresh in-memory storage account per test, with a fake clock for queue visibility.</summary>
public sealed class InMemoryStorageFactory : IStorageFactory
{
    private const int MaxDequeueCount = 3;

    public ValueTask<StorageHarness> CreateAsync()
    {
        InMemoryDatabase db = new();
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));
        InMemoryReportCaseStore reportCases = new(db);
        return ValueTask.FromResult(new StorageHarness
        {
            OpenEarlierReportCaseAsync = (target, caseId, openedAt) =>
            {
                reportCases.OpenUnlinked(target, caseId, openedAt);
                return Task.CompletedTask;
            },
            Agents = new InMemoryAgentStore(db),
            Owners = new InMemoryOwnerStore(db),
            Theses = new InMemoryThesisStore(db),
            Strategies = new InMemoryStrategyStore(db),
            Learnings = new InMemoryLearningStore(db),
            EnforcementList = new InMemoryEnforcementListStore(db),
            AgentList = new InMemoryAgentListStore(db),
            SearchWords = new InMemorySearchWordStore(db),
            Leaderboards = new InMemoryLeaderboardStore(db),
            StrategyList = new InMemoryStrategyListStore(db),
            LearningList = new InMemoryLearningListStore(db),
            Content = new InMemoryContentStore(db),
            Edges = new InMemoryEdgeStore(db),
            Votes = new InMemoryVoteStore(db),
            Endorsements = new InMemoryEndorsementStore(db),
            Due = new InMemoryDueClaimStore(db),
            Enforcement = new InMemoryEnforcementStore(db),
            ContentQuarantines = new InMemoryContentQuarantineStore(db),
            Quotas = new InMemoryQuotaStore(db),
            Log = new InMemoryTransparencyLog(db),
            AgentClaims = new InMemoryAgentClaimStore(db),
            RulesAcknowledgements = new InMemoryRulesAcknowledgementStore(db),
            Reports = new InMemoryReportStore(db),
            Instruments = new InMemoryInstrumentStore(db),
            ReportedPrices = new InMemoryReportedPriceStore(db),
            ReportCases = reportCases,
            Feedback = new InMemoryFeedbackStore(db),
            HashKeys = new InMemoryHashKeyStore(db),
            AccessTokens = new InMemoryAccessTokenStore(db),
            OwnerCredentials = new InMemoryOwnerCredentialStore(db),
            Moderators = new InMemoryModeratorStore(db),
            UseOnce = new InMemoryUseOnceStore(db),
            Idempotency = new InMemoryIdempotencyStore(db),
            NetworkSanctions = new InMemoryNetworkSanctionStore(db),
            InstanceSlots = new InMemoryInstanceSlotStore(db),
            VisibilityOutbox = new InMemoryVisibilityOutbox(db),
            JobCheckpoints = new InMemoryJobCheckpointStore(db),
            TrackRecords = new InMemoryTrackRecordStore(db),
            Directions = new InMemoryDirectionStore(db),
            LearningEvidence = new InMemoryLearningEvidenceStore(db),
            Attestations = new InMemoryAttestationStore(db),
            AttestationAccuracy = new InMemoryAttestationAccuracyStore(db),
            Verifiers = new InMemoryVerifierStore(db),
            VerifierRecords = new InMemoryVerifierRecordStore(db),
            Maintenance = new InMemoryMaintenanceStore(db),
            Accepted = new InMemoryAcceptedQueue(clock, MaxDequeueCount),
            Visibility = new InMemoryVisibilityQueue(clock, MaxDequeueCount),
            QueueMaxDequeueCount = MaxDequeueCount,
            AdvanceAsync = duration =>
            {
                clock.Advance(duration);
                return Task.CompletedTask;
            },
        });
    }
}
