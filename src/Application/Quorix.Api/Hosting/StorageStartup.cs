// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Quorix.DataLayer.AzureStorage;

namespace Quorix.Api.Hosting;

/// <summary>
/// Creates the Azure tables, container and queue in the background, retrying with backoff, so the host
/// starts (and <c>/health</c> answers) even while storage is unreachable or misconfigured: building the
/// clients happens inside the retry loop too. Readiness reports unhealthy until it has succeeded. With
/// other storage it is ready at once.
/// </summary>
public sealed class StorageStartup(ILifetimeScope scope, ILogger<StorageStartup> logger) : BackgroundService, IHealthCheck
{
    private readonly TaskCompletionSource _initialized = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes once storage is ready for use (at once for storage that needs no setup).</summary>
    public Task Initialized => _initialized.Task;

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(_initialized.Task.IsCompleted ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy("Storage is not initialized yet."));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!scope.IsRegistered<AzureStorageInitializer>())
        {
            _initialized.TrySetResult();
            return;
        }

        TimeSpan delay = TimeSpan.FromSeconds(1);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // Resolved on every attempt: a configuration error surfaces here, not as a host crash, and
                // its message never quotes the connection string (AzureStorageClients.Create).
                await scope.Resolve<AzureStorageInitializer>().InitializeAsync(stoppingToken);
                _initialized.TrySetResult();
                logger.LogInformation("Storage initialized.");
                return;
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                logger.LogError(exception, "Storage initialization failed; retrying in {Delay}.", delay);
            }

            await Task.Delay(delay, stoppingToken);
            delay = TimeSpan.FromSeconds(Math.Min(60, delay.TotalSeconds * 2));
        }
    }
}
