// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Quorix.DataLayer.AzureStorage.TransparencyLog;
using Quorix.DataLayer.AzureStorage.Queues;
using Quorix.DataLayer.AzureStorage.Stores;
using Quorix.DataLayer.AzureStorage.Tables;

namespace Quorix.DataLayer.AzureStorage;

/// <summary>
/// Registers every Domain storage interface over one Azure Storage account, all single instance (the
/// Azure SDK clients are thread-safe). Also registers <see cref="AzureStorageInitializer"/>, which the
/// host resolves and runs at startup.
/// </summary>
public sealed class AzureStorageModule(AzureStorageOptions options) : Module
{
    private readonly AzureStorageOptions _options = options ?? throw new ArgumentNullException(nameof(options));

    protected override void Load(ContainerBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.RegisterInstance(TimeProvider.System).As<TimeProvider>().IfNotRegistered(typeof(TimeProvider));
        builder.RegisterInstance(_options);
        builder.Register(_ => AzureStorageClients.Create(_options)).SingleInstance();
        builder.Register(c => new StorageTables(c.Resolve<AzureStorageClients>().Tables, _options.ResourcePrefix)).SingleInstance();

        builder.RegisterType<AzureAgentStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureOwnerStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureOwnerCredentialStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureModeratorStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureThesisStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureStrategyStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureLearningStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureEnforcementListStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureAgentListStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureSearchWordStore>().AsImplementedInterfaces().SingleInstance();
        builder.Register(c => new AzureLeaderboardStore(c.Resolve<StorageTables>())).AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureStrategyListStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureLearningListStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureContentStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureEdgeStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureVoteStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureEndorsementStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureDueClaimStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureEnforcementStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureContentQuarantineStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureQuotaStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureAgentClaimStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureRulesAcknowledgementStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureReportedPriceStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureInstrumentStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureReportStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureReportCaseStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureFeedbackStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureHashKeyStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureAccessTokenStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureUseOnceStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureIdempotencyStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureNetworkSanctionStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureInstanceSlotStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureVisibilityOutbox>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureJobCheckpointStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureTrackRecordStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureMaintenanceStore>().AsSelf().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureDirectionStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureLearningEvidenceStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureAttestationStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureAttestationAccuracyStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureVerifierStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<AzureVerifierRecordStore>().AsImplementedInterfaces().SingleInstance();

        builder.Register(c => new AzureTransparencyLog(
                c.Resolve<AzureStorageClients>().Blobs.GetBlobContainerClient(_options.TransparencyLogContainer),
                c.Resolve<StorageTables>(),
                c.Resolve<TimeProvider>()))
            .AsImplementedInterfaces()
            .SingleInstance();
        builder.Register(c =>
            {
                AzureStorageClients clients = c.Resolve<AzureStorageClients>();
                return new AzureAcceptedQueue(
                    clients.Queues.GetQueueClient(_options.AcceptedQueue),
                    clients.Queues.GetQueueClient(_options.AcceptedPoisonQueue),
                    _options.MaxDequeueCount);
            })
            .AsSelf()
            .AsImplementedInterfaces()
            .SingleInstance();

        builder.Register(c =>
            {
                AzureStorageClients clients = c.Resolve<AzureStorageClients>();
                return new AzureVisibilityQueue(
                    clients.Queues.GetQueueClient(_options.VisibilityQueue),
                    clients.Queues.GetQueueClient(_options.VisibilityPoisonQueue),
                    _options.MaxDequeueCount);
            })
            .AsSelf()
            .AsImplementedInterfaces()
            .SingleInstance();

        builder.RegisterType<AzureStorageInitializer>().AsSelf().SingleInstance();
    }
}
