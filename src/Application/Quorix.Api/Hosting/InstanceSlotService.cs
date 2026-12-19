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
public sealed class InstanceSlotService(ILifetimeScope scope, StorageStartup storage) : BackgroundService, IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        // A fixed Api:InstanceId registers options rather than a source; it is always held.
        int instance = -1;
        bool held = scope.TryResolve(out IInstanceIdSource? source)
            ? source.TryGetInstance(out instance)
            : scope.TryResolve(out QxIdGeneratorOptions? options) && (instance = options.InstanceId) >= 0;
        return Task.FromResult(held
            ? HealthCheckResult.Healthy($"ID instance {instance}.")
            : HealthCheckResult.Unhealthy("This process holds no ID instance; set Api:InstanceId or give it storage to lease one from."));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!scope.TryResolve(out InstanceSlotLeaser? leaser))
        {
            return;
        }

        await storage.Initialized.WaitAsync(stoppingToken);
        await leaser.RunAsync(stoppingToken);
    }
}

/// <summary>The instance source of a process that has neither a configured instance nor storage: none, ever.</summary>
internal sealed class NoInstance : IInstanceIdSource
{
    public bool TryGetInstance(out int instance)
    {
        instance = -1;
        return false;
    }
}
