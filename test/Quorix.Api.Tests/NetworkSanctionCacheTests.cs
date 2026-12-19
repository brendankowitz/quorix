// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using Autofac;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Quorix.Api.Abuse;
using Quorix.Api.Configuration;
using Quorix.Api.Hosting;
using Quorix.Api.Tests.Infrastructure;
using Quorix.DataLayer.InMemory;
using Quorix.DataLayer.InMemory.Stores;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Network;
using Quorix.Domain.Storage;

namespace Quorix.Api.Tests;

public sealed class NetworkSanctionCacheTests
{
    private static readonly DateTimeOffset Start = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenSanctionsThatCannotBeLoaded_WhenTheReplicaStarts_ThenItIsNotReadyUntilTheFirstLoadSucceeds()
    {
        // Arrange
        ScriptedSanctionStore store = new(new InMemoryNetworkSanctionStore(new InMemoryDatabase())) { Failing = true };
        using ApiFactory factory = new();
        factory.TestServices = services => services.AddSingleton<INetworkSanctionStore>(store);
        using HttpClient client = factory.Client();

        // Act
        HttpStatusCode whileFailing = await ReadinessAfterAsync(client, () => store.Calls >= 1);
        store.Failing = false;
        factory.Clock.Advance(new AbuseOptions().SanctionRefreshInterval);
        HttpStatusCode afterLoad = await ReadinessAfterAsync(client, () => store.Calls >= 2, HttpStatusCode.OK);

        // Assert
        whileFailing.ShouldBe(HttpStatusCode.ServiceUnavailable);
        afterLoad.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GivenALoadedList_WhenReloadsKeepFailingPastTheStaleLimit_ThenTheReplicaIsNotReady()
    {
        // Arrange
        ScriptedSanctionStore store = new(new InMemoryNetworkSanctionStore(new InMemoryDatabase()));
        using Harness harness = new(store);
        await harness.Cache.RefreshAsync(Ct);
        HealthStatus loaded = await harness.HealthAsync();

        // Act
        store.Failing = true;
        harness.Clock.Advance(Harness.Interval * NetworkSanctionCache.StaleAfterIntervals);
        HealthStatus atLimit = await harness.HealthAsync();
        harness.Clock.Advance(TimeSpan.FromSeconds(1));
        HealthStatus past = await harness.HealthAsync();

        // Assert
        loaded.ShouldBe(HealthStatus.Healthy);
        atLimit.ShouldBe(HealthStatus.Healthy);
        past.ShouldBe(HealthStatus.Unhealthy);
    }

    [Fact]
    public async Task GivenTwoOverlappingReloads_WhenTheEarlierOneFinishesLast_ThenItDoesNotReplaceTheNewerList()
    {
        // Arrange: the first reload stalls with the old (empty) list while a block is added and reloaded.
        InMemoryNetworkSanctionStore inner = new(new InMemoryDatabase());
        ScriptedSanctionStore store = new(inner);
        using Harness harness = new(store);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        store.HoldNext = release.Task;
        Task stale = harness.Cache.RefreshAsync(Ct);
        await inner.AppendAsync(new NetworkSanction(QxId.Create(Start, 1, 1), NetworkPrefix.Parse("198.51.100.0/24"), NetworkSanctionAction.Block, "abuse.test", QxId.Create(Start, 1, 2), Start, Start.AddHours(1), "r1", null), Ct);
        await harness.Cache.RefreshAsync(Ct);

        // Act
        release.SetResult();
        await stale;

        // Assert
        harness.Cache.Match(IPAddress.Parse("198.51.100.7")).ShouldNotBeNull().Action.ShouldBe(NetworkSanctionAction.Block);
    }

    private static async Task<HttpStatusCode> ReadinessAfterAsync(HttpClient client, Func<bool> condition, HttpStatusCode? until = null)
    {
        HttpStatusCode status = HttpStatusCode.ServiceUnavailable;
        for (int attempt = 0; attempt < 200; attempt++)
        {
            using HttpResponseMessage response = await client.GetAsync(new Uri("/ready", UriKind.Relative), Ct);
            status = response.StatusCode;
            if (condition() && (until is null || status == until))
            {
                break;
            }

            await Task.Delay(25, Ct);
        }

        return status;
    }

    /// <summary>A cache over a scripted store, outside any host.</summary>
    private sealed class Harness : IDisposable
    {
        private readonly IContainer _container;

        public Harness(INetworkSanctionStore store)
        {
            ContainerBuilder builder = new();
            builder.RegisterInstance(store).As<INetworkSanctionStore>();
            _container = builder.Build();
            Cache = new NetworkSanctionCache(_container, new StorageStartup(_container, NullLogger<StorageStartup>.Instance), Options.Create(new AbuseOptions()), Clock, NullLogger<NetworkSanctionCache>.Instance);
        }

        public FakeTimeProvider Clock { get; } = new(Start);

        public NetworkSanctionCache Cache { get; }

        public static TimeSpan Interval => new AbuseOptions().SanctionRefreshInterval;

        public async Task<HealthStatus> HealthAsync() => (await Cache.CheckHealthAsync(new HealthCheckContext(), Ct)).Status;

        public void Dispose()
        {
            Cache.Dispose();
            _container.Dispose();
        }
    }

    /// <summary>A sanction store that can fail, or hold one read with the list it saw at the start.</summary>
    private sealed class ScriptedSanctionStore(INetworkSanctionStore inner) : INetworkSanctionStore
    {
        private int _calls;

        public bool Failing { get; set; }

        public Task? HoldNext { get; set; }

        public int Calls => Volatile.Read(ref _calls);

        public Task<WriteOutcome> AppendAsync(NetworkSanction sanction, CancellationToken cancellationToken) => inner.AppendAsync(sanction, cancellationToken);

        public Task<NetworkSanction?> GetAsync(QxId sanctionId, CancellationToken cancellationToken) => inner.GetAsync(sanctionId, cancellationToken);

        public Task<NetworkSanction?> GetLiftAsync(QxId liftedId, CancellationToken cancellationToken) => inner.GetLiftAsync(liftedId, cancellationToken);

        public async Task<IReadOnlyList<NetworkSanction>> ListInForceAsync(DateTimeOffset now, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            if (Failing)
            {
                throw new InvalidOperationException("sanctions unavailable");
            }

            IReadOnlyList<NetworkSanction> seen = await inner.ListInForceAsync(now, cancellationToken);
            if (HoldNext is { } hold)
            {
                HoldNext = null;
                await hold;
            }

            return seen;
        }
    }
}
