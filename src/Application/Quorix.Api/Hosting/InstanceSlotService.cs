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
/// leaser keeps renewing until <see cref="IHostApplicationLifetime.ApplicationStopped"/>, which fires after
/// every hosted service, the web server included, has stopped. Only then is the slot released, waiting at
/// most <see cref="ReleaseWait"/>.
/// </remarks>
public sealed class InstanceSlotService(ILifetimeScope scope, StorageStartup storage, IHostApplicationLifetime lifetime, TimeProvider timeProvider) : IHostedService, IHealthCheck, IDisposable
{
    /// <summary>The longest shutdown waits for the release to reach storage.</summary>
    public static readonly TimeSpan ReleaseWait = TimeSpan.FromSeconds(10);

    private readonly CancellationTokenSource _stop = new();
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
            lifetime.ApplicationStopped.Register(ReleaseAfterDrain);
        }

        return Task.CompletedTask;
    }

    /// <summary>Does nothing: the lease is kept while the server drains and released after it has stopped.</summary>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public void Dispose() => _stop.Dispose();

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

    // ApplicationStopped callbacks are synchronous; the bounded wait lets the release finish before exit.
    private void ReleaseAfterDrain()
    {
        _stop.Cancel();
        _loop.Wait(ReleaseWait);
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
