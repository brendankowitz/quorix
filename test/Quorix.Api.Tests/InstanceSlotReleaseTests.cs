// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Quorix.Api.Hosting;
using Quorix.Application.Infrastructure;
using Quorix.DataLayer.InMemory;
using Quorix.DataLayer.InMemory.Stores;
using Quorix.Domain.Storage;

namespace Quorix.Api.Tests;

/// <summary>
/// The slot release must finish inside every stop of the host. A test host and the program's run loop both
/// stop the same host, at once; an <see cref="IHostApplicationLifetime.ApplicationStopped"/> callback runs in
/// only one of those stops, so the other could return while the slot was still held.
/// </summary>
public sealed class InstanceSlotReleaseTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenTwoConcurrentStopsOfOneHost_WhenTheReleaseIsSlow_ThenNeitherStopReturnsBeforeTheSlotIsReleased()
    {
        // Arrange
        GatedReleaseStore store = new(new InMemoryInstanceSlotStore(new InMemoryDatabase()));
        await using IContainer scope = LeasingContainer(store);

        HostApplicationBuilder builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        StorageStartup storage = new(scope, NullLogger<StorageStartup>.Instance);
        builder.Services.AddHostedService(_ => storage);
        builder.Services.AddHostedService(_ => new InstanceSlotService(scope, storage, TimeProvider.System));
        using IHost host = builder.Build();
        await host.StartAsync(Ct);

        InstanceSlotLeaser leaser = scope.Resolve<InstanceSlotLeaser>();
        for (int attempt = 0; attempt < 100 && !leaser.IsHolding; attempt++)
        {
            await Task.Delay(20, Ct);
        }

        leaser.IsHolding.ShouldBeTrue();
        store.HoldRenewals();

        // Act
        Task first = Task.Run(() => host.StopAsync(Ct), Ct);
        Task second = Task.Run(() => host.StopAsync(Ct), Ct);
        await store.Releasing.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await Task.Delay(200, Ct);
        bool returnedBeforeRelease = first.IsCompleted || second.IsCompleted;
        store.LetRenewalsThrough();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5), Ct);

        // Assert
        returnedBeforeRelease.ShouldBeFalse("A stop of the host returned while the slot release was still in flight.");
        leaser.IsHolding.ShouldBeFalse();
        store.Released.ShouldBeTrue();
    }

    [Fact]
    public async Task GivenAServiceTheHostHasStoppedAndDisposed_WhenAConcurrentStopReachesItLate_ThenThatStopCompletesWithoutThrowing()
    {
        // Arrange: the second stop of a test host can reach the service after the first stop has disposed it.
        await using IContainer scope = LeasingContainer(new InMemoryInstanceSlotStore(new InMemoryDatabase()));
        using StorageStartup storage = new(scope, NullLogger<StorageStartup>.Instance);
        await storage.StartAsync(Ct);
        InstanceSlotService stopped = new(scope, storage, TimeProvider.System);
        await stopped.StartAsync(Ct);
        await stopped.StoppedAsync(Ct);
        stopped.Dispose();
        InstanceSlotService neverStopped = new(scope, storage, TimeProvider.System);
        neverStopped.Dispose();

        // Act
        Exception? late = await Record.ExceptionAsync(() => stopped.StoppedAsync(Ct));
        Exception? afterDisposal = await Record.ExceptionAsync(() => neverStopped.StoppedAsync(Ct));

        // Assert
        late.ShouldBeNull();
        afterDisposal.ShouldBeNull();
        scope.Resolve<InstanceSlotLeaser>().IsHolding.ShouldBeFalse();
    }

    private static IContainer LeasingContainer(IInstanceSlotStore store)
    {
        ContainerBuilder container = new();
        container.RegisterInstance(store);
        container.RegisterInstance(TimeProvider.System);
        container.RegisterInstance(NullLogger<InstanceSlotLeaser>.Instance).As<ILogger<InstanceSlotLeaser>>();
        container.RegisterType<InstanceSlotLeaser>().SingleInstance();
        return container.Build();
    }

    /// <summary>A slot store whose renewals, once held, wait until they are let through.</summary>
    private sealed class GatedReleaseStore(IInstanceSlotStore inner) : IInstanceSlotStore
    {
        private readonly TaskCompletionSource _releasing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile bool _held;
        private volatile bool _released;

        /// <summary>Completes once a held renewal (the release) has reached the store.</summary>
        public Task Releasing => _releasing.Task;

        public bool Released => _released;

        public void HoldRenewals() => _held = true;

        public void LetRenewalsThrough() => _gate.TrySetResult();

        public Task<Versioned<InstanceSlotLease>?> TryClaimAsync(InstanceSlotLease lease, DateTimeOffset now, CancellationToken cancellationToken) =>
            inner.TryClaimAsync(lease, now, cancellationToken);

        public async Task<Versioned<InstanceSlotLease>?> TryRenewAsync(InstanceSlotLease lease, VersionToken expected, CancellationToken cancellationToken)
        {
            if (!_held)
            {
                return await inner.TryRenewAsync(lease, expected, cancellationToken);
            }

            _releasing.TrySetResult();
            await _gate.Task;
            Versioned<InstanceSlotLease>? renewed = await inner.TryRenewAsync(lease, expected, cancellationToken);
            _released = renewed is not null;
            return renewed;
        }
    }
}
