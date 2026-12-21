// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Quorix.Application.Infrastructure;
using Quorix.Domain.Identifiers;

namespace Quorix.Api.Hosting;

/// <summary>
/// Runs <see cref="InstanceSlotLeaser"/> once storage is initialized, and reports readiness: ready only
/// while this process holds an ID instance (always, when <c>Api:InstanceId</c> fixes one). Requests that
/// would mint an ID while none is held get 503.
/// </summary>
/// <remarks>
/// The lease outlives the host's stop: requests still draining when the server stops may mint IDs, so the
/// leaser keeps renewing until <see cref="StoppedAsync"/>, which the host awaits after every hosted service,
/// the web server included, has stopped. Only then is the slot released, waiting at most
/// <see cref="ReleaseWait"/>. The release is awaited inside the host's stop rather than run from an
/// <see cref="IHostApplicationLifetime.ApplicationStopped"/> callback: when two callers stop the host at once
/// (the program's run loop and a test host, say), only one of them runs those callbacks and the other's stop
/// can return before the release has happened. Every stop awaits <see cref="StoppedAsync"/> itself.
/// </remarks>
public sealed class InstanceSlotService(ILifetimeScope scope, StorageStartup storage, TimeProvider timeProvider) : IHostedLifecycleService, IHealthCheck, IDisposable
{
    /// <summary>The longest shutdown waits for the release to reach storage.</summary>
    public static readonly TimeSpan ReleaseWait = TimeSpan.FromSeconds(10);

    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _releaseGate = new();
    private Task? _release;
    private Task _loop = Task.CompletedTask;

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        // The leaser is built from storage only once storage is initialized, so a misconfigured store is
        // reported by the storage check and not resolved (and failed) here on every probe.
        if (scope.IsRegistered<InstanceSlotLeaser>() && !storage.Initialized.IsCompleted)
        {
            return Task.FromResult(HealthCheckResult.Unhealthy("Waiting for storage before leasing an ID instance."));
        }

        // A fixed Api:InstanceId registers options rather than a source; it is always held.
        int instance = -1;
        bool held = scope.TryResolve(out IInstanceIdSource? source)
            ? source.TryGetInstance(timeProvider.GetUtcNow(), out instance)
            : scope.TryResolve(out QxIdGeneratorOptions? options) && (instance = options.InstanceId) >= 0;
        return Task.FromResult(held
            ? HealthCheckResult.Healthy($"ID instance {instance}.")
            : HealthCheckResult.Unhealthy("This process holds no ID instance; set Api:InstanceId or give it storage to lease one from."));
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (scope.IsRegistered<InstanceSlotLeaser>())
        {
            _loop = RunAsync();
        }

        return Task.CompletedTask;
    }

    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Does nothing: the lease is kept while the server drains and released after it has stopped.</summary>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Releases the slot once every hosted service has stopped, waiting at most <see cref="ReleaseWait"/>
    /// whatever the host's shutdown token says: a release cut short leaves the slot to expire on its own.
    /// Safe to call more than once and concurrently; each call waits for the same release.
    /// </summary>
    public Task StoppedAsync(CancellationToken cancellationToken)
    {
        // The first stop starts the release and every later one waits for that same task: a stop that comes
        // after the host has disposed this service must not touch the disposed token source.
        lock (_releaseGate)
        {
            return _release ??= ReleaseAsync();
        }
    }

    private async Task ReleaseAsync()
    {
        await _stop.CancelAsync();
        try
        {
            await _loop.WaitAsync(ReleaseWait, CancellationToken.None);
        }
        catch (TimeoutException)
        {
            // The lease expires by itself; shutdown does not wait any longer for it.
        }
    }

    public void Dispose()
    {
        // A stop that only comes after disposal has nothing left to release.
        lock (_releaseGate)
        {
            _release ??= Task.CompletedTask;
        }

        _stop.Dispose();
    }

    private async Task RunAsync()
    {
        try
        {
            await storage.Initialized.WaitAsync(_stop.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        // Resolved only now: storage built its clients, so resolving the leaser's store cannot fail on configuration.
        await scope.Resolve<InstanceSlotLeaser>().RunAsync(_stop.Token);
    }
}

/// <summary>The instance source of a process that has neither a configured instance nor storage: none, ever.</summary>
internal sealed class NoInstance : IInstanceIdSource
{
    public bool TryGetInstance(DateTimeOffset at, out int instance)
    {
        instance = -1;
        return false;
    }
}
