// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Quorix.DataLayer.AzureStorage;

namespace Quorix.Api.Hosting;

/// <summary>
/// Creates the Azure tables, container and queue in the background, retrying with backoff, so the host
/// starts (and <c>/health</c> answers) even while storage is unreachable. Readiness reports unhealthy
/// until it has succeeded. With other storage it is ready at once.
/// </summary>
public sealed class StorageStartup(ILifetimeScope scope, ILogger<StorageStartup> logger) : BackgroundService, IHealthCheck
{
    private volatile bool _ready;

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(_ready ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy("Storage is not initialized yet."));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!scope.TryResolve(out AzureStorageInitializer? initializer))
        {
            _ready = true;
            return;
        }

        TimeSpan delay = TimeSpan.FromSeconds(1);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await initializer.InitializeAsync(stoppingToken);
                _ready = true;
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
