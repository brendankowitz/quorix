// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Quorix.DataLayer.InMemory.Queues;
using Quorix.DataLayer.InMemory.Stores;

namespace Quorix.DataLayer.InMemory;

/// <summary>
/// Registers every Domain storage interface over one shared <see cref="InMemoryDatabase"/>, all single
/// instance, so a process without Azure Storage (tests, a quick local run) behaves like one storage account.
/// Uses a registered <see cref="TimeProvider"/> for queue visibility, or the system clock when there is none.
/// A store registered before the module (a test double) stays the default.
/// </summary>
public sealed class InMemoryStorageModule : Module
{
    protected override void Load(ContainerBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.RegisterInstance(TimeProvider.System).As<TimeProvider>().IfNotRegistered(typeof(TimeProvider));
        builder.RegisterType<InMemoryDatabase>().AsSelf().SingleInstance();

        builder.RegisterType<InMemoryAgentStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryOwnerStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryOwnerCredentialStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryModeratorStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryThesisStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryStrategyStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryLearningStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryEnforcementListStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryAgentListStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemorySearchWordStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryLeaderboardStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryStrategyListStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryLearningListStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryContentStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryEdgeStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryVoteStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryEndorsementStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryDueClaimStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryEnforcementStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryContentQuarantineStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryQuotaStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryTransparencyLog>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryAgentClaimStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryRulesAcknowledgementStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryReportedPriceStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryInstrumentStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryReportStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryReportCaseStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryFeedbackStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryHashKeyStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryAccessTokenStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryUseOnceStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryIdempotencyStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryNetworkSanctionStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryInstanceSlotStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryVisibilityOutbox>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryJobCheckpointStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryTrackRecordStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryMaintenanceStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryDirectionStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryLearningEvidenceStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryAttestationStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryAttestationAccuracyStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryVerifierStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.RegisterType<InMemoryVerifierRecordStore>().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.Register(c => new InMemoryAcceptedQueue(c.Resolve<TimeProvider>())).AsSelf().AsImplementedInterfaces().SingleInstance().PreserveExistingDefaults();
        builder.Register(c => new InMemoryVisibilityQueue(c.Resolve<TimeProvider>())).AsSelf().AsImplementedInterfaces().SingleInstance();
    }
}
