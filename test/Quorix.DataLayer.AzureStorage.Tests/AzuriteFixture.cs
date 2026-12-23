// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Azure;
using Azure.Data.Tables;
using Azure.Storage.Blobs;
using Azure.Storage.Queues;
using Quorix.DataLayer.AzureStorage.TransparencyLog;
using Quorix.DataLayer.AzureStorage.Queues;
using Quorix.DataLayer.AzureStorage.Stores;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.DataLayer.AzureStorage.Tests;
using Quorix.DataLayer.Testing;

[assembly: AssemblyFixture(typeof(AzuriteFixture))]

namespace Quorix.DataLayer.AzureStorage.Tests;

/// <summary>
/// One storage account for the whole test run: Azurite locally, or whatever <see cref="ConnectionStringVariable"/>
/// names. Every resource gets a prefix unique to the run, so runs never see each other's data, and the
/// fixture deletes them at the end. Each test gets its own queue.
/// </summary>
public sealed class AzuriteFixture : IAsyncLifetime, IStorageFactory
{
    /// <summary>The environment variable holding the storage connection string.</summary>
    public const string ConnectionStringVariable = "QUORIX_TEST_STORAGE";

    /// <summary>Used when <see cref="ConnectionStringVariable"/> is unset outside CI.</summary>
    public const string DevelopmentStorage = "UseDevelopmentStorage=true";

    private const int MaxDequeueCount = 3;

    /// <summary>Extra wait after a queue visibility period, for the service's clock granularity.</summary>
    private static readonly TimeSpan VisibilitySlack = TimeSpan.FromMilliseconds(400);

    private readonly string _connectionString = ResolveConnectionString(Environment.GetEnvironmentVariable);

    /// <summary>The connection string in use, for tests that build their own clients.</summary>
    public string ConnectionString => _connectionString;

    public AzuriteFixture()
    {
        Prefix = "t" + DateTime.UtcNow.ToString("yyMMddHHmmss", CultureInfo.InvariantCulture) + Guid.NewGuid().ToString("N")[..6];
        Clients = new AzureStorageClients(
            new TableServiceClient(_connectionString, new TableClientOptions { Retry = { MaxRetries = 2, NetworkTimeout = TimeSpan.FromSeconds(20) } }),
            new BlobServiceClient(_connectionString, new BlobClientOptions { Retry = { MaxRetries = 2, NetworkTimeout = TimeSpan.FromSeconds(20) } }),
            new QueueServiceClient(_connectionString, new QueueClientOptions { Retry = { MaxRetries = 2, NetworkTimeout = TimeSpan.FromSeconds(20) } }));
        Options = new AzureStorageOptions { ConnectionString = _connectionString, ResourcePrefix = Prefix, MaxDequeueCount = MaxDequeueCount };
        Tables = new StorageTables(Clients.Tables, Prefix);
    }

    /// <summary>The prefix on every table, container and queue of this run.</summary>
    public string Prefix { get; }

    public AzureStorageClients Clients { get; }

    public AzureStorageOptions Options { get; }

    public StorageTables Tables { get; }

    public BlobContainerClient LogContainer => Clients.Blobs.GetBlobContainerClient(Options.TransparencyLogContainer);

    /// <summary>
    /// The connection string: the variable when set; otherwise Azurite's development storage locally, and a
    /// failure in CI, where a silently different target would hide a misconfigured pipeline.
    /// </summary>
    public static string ResolveConnectionString(Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        string? configured = environment(ConnectionStringVariable);
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }

        if (string.Equals(environment("CI"), "true", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Set {ConnectionStringVariable} to the storage connection string for the Azure Storage tests ({DevelopmentStorage} with Azurite running). CI must not fall back silently.");
        }

        return DevelopmentStorage;
    }

    public async ValueTask InitializeAsync()
    {
        try
        {
            await Tables.CreateAllAsync(CancellationToken.None);
            await LogContainer.CreateIfNotExistsAsync();
        }
        catch (Exception exception) when (exception is RequestFailedException or AggregateException or HttpRequestException)
        {
            throw new InvalidOperationException(
                $"Cannot reach Azure Storage through {ConnectionStringVariable} or {DevelopmentStorage}. Start Azurite first: "
                + "azurite --silent --inMemoryPersistence --skipApiVersionCheck --loose (this SDK needs --skipApiVersionCheck)",
                exception);
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (string table in TableNames.All)
        {
            await Tables.Get(table).DeleteAsync();
        }

        await LogContainer.DeleteIfExistsAsync();
    }

    public async ValueTask<StorageHarness> CreateAsync()
    {
        string queueName = Prefix + "q" + Guid.NewGuid().ToString("N")[..12];
        QueueClient queue = Clients.Queues.GetQueueClient(queueName);
        QueueClient poison = Clients.Queues.GetQueueClient(queueName + "-poison");
        AzureAcceptedQueue accepted = new(queue, poison, MaxDequeueCount);
        await accepted.CreateIfNotExistsAsync(CancellationToken.None);
        QueueClient visibilityQueue = Clients.Queues.GetQueueClient(queueName + "v");
        QueueClient visibilityPoison = Clients.Queues.GetQueueClient(queueName + "v-poison");
        AzureVisibilityQueue visibility = new(visibilityQueue, visibilityPoison, MaxDequeueCount);
        await visibility.CreateIfNotExistsAsync(CancellationToken.None);
        return new StorageHarness
        {
            // The row exactly as that build wrote it.
            OpenEarlierReportCaseAsync = (target, caseId, openedAt) => Tables.ReportCases.TryAddAsync(
                new TableEntity(AzureReportCaseStore.OpenPartition, target.ToString())
                {
                    ["i"] = caseId.ToString(),
                    ["tg"] = target.ToString(),
                    ["at"] = openedAt.UtcTicks,
                },
                CancellationToken.None),
            Agents = new AzureAgentStore(Tables),
            Owners = new AzureOwnerStore(Tables),
            Theses = new AzureThesisStore(Tables),
            Strategies = new AzureStrategyStore(Tables),
            Learnings = new AzureLearningStore(Tables),
            EnforcementList = new AzureEnforcementListStore(Tables),
            AgentList = new AzureAgentListStore(Tables),
            SearchWords = new AzureSearchWordStore(Tables),
            Leaderboards = new AzureLeaderboardStore(Tables, "peer-" + queueName),
            StrategyList = new AzureStrategyListStore(Tables),
            LearningList = new AzureLearningListStore(Tables),
            Content = new AzureContentStore(Tables),
            Edges = new AzureEdgeStore(Tables),
            Votes = new AzureVoteStore(Tables),
            Endorsements = new AzureEndorsementStore(Tables),
            Due = new AzureDueClaimStore(Tables),
            Enforcement = new AzureEnforcementStore(Tables),
            ContentQuarantines = new AzureContentQuarantineStore(Tables),
            Quotas = new AzureQuotaStore(Tables),
            Log = new AzureTransparencyLog(LogContainer, Tables, TimeProvider.System),
            AgentClaims = new AzureAgentClaimStore(Tables),
            RulesAcknowledgements = new AzureRulesAcknowledgementStore(Tables),
            Reports = new AzureReportStore(Tables),
            Instruments = new AzureInstrumentStore(Tables),
            ReportedPrices = new AzureReportedPriceStore(Tables),
            ReportCases = new AzureReportCaseStore(Tables),
            Feedback = new AzureFeedbackStore(Tables),
            HashKeys = new AzureHashKeyStore(Tables),
            AccessTokens = new AzureAccessTokenStore(Tables),
            OwnerCredentials = new AzureOwnerCredentialStore(Tables),
            Moderators = new AzureModeratorStore(Tables),
            UseOnce = new AzureUseOnceStore(Tables),
            Idempotency = new AzureIdempotencyStore(Tables),
            NetworkSanctions = new AzureNetworkSanctionStore(Tables),
            InstanceSlots = new AzureInstanceSlotStore(Tables),
            VisibilityOutbox = new AzureVisibilityOutbox(Tables),
            JobCheckpoints = new AzureJobCheckpointStore(Tables),
            TrackRecords = new AzureTrackRecordStore(Tables),
            Directions = new AzureDirectionStore(Tables),
            LearningEvidence = new AzureLearningEvidenceStore(Tables),
            Attestations = new AzureAttestationStore(Tables),
            AttestationAccuracy = new AzureAttestationAccuracyStore(Tables),
            Verifiers = new AzureVerifierStore(Tables),
            VerifierRecords = new AzureVerifierRecordStore(Tables),
            Maintenance = new AzureMaintenanceStore(Tables),
            Accepted = accepted,
            Visibility = visibility,
            QueueMaxDequeueCount = MaxDequeueCount,
            AdvanceAsync = duration => Task.Delay(duration + VisibilitySlack),
            Cleanup = async () =>
            {
                await queue.DeleteIfExistsAsync();
                await poison.DeleteIfExistsAsync();
                await visibilityQueue.DeleteIfExistsAsync();
                await visibilityPoison.DeleteIfExistsAsync();
            },
        };
    }
}
