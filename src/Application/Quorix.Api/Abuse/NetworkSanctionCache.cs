// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Net;
using Autofac;
using Autofac.Core;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Quorix.Api.Configuration;
using Quorix.Api.Hosting;
using Quorix.Domain.Network;
using Quorix.Domain.Storage;

namespace Quorix.Api.Abuse;

/// <summary>
/// This replica's copy of the network sanctions in force, reloaded every
/// <see cref="AbuseOptions.SanctionRefreshInterval"/> (and at once after a moderator changes one here),
/// so the check before authentication costs no storage call. The replica is not ready (<c>/ready</c>
/// answers 503, so the platform routes it no traffic) until the first load succeeds, and stops being
/// ready when no load has succeeded for <see cref="StaleAfterIntervals"/> intervals: a replica that cannot
/// read the sanctions does not serve the networks they block. A failed reload keeps the last good list
/// and is logged. Reloads can overlap (the timer and a moderator's change); one that started earlier
/// never replaces the list a later one loaded. The first load waits for storage to be initialized, so a
/// fresh account does not fail it; a host without storage never loads, and has no sanctions to enforce.
/// </summary>
public sealed partial class NetworkSanctionCache(ILifetimeScope scope, StorageStartup storage, IOptions<AbuseOptions> options, TimeProvider timeProvider, ILogger<NetworkSanctionCache> logger)
    : BackgroundService, IHealthCheck
{
    /// <summary>How many refresh intervals may pass without a successful load before the replica is unready.</summary>
    public const int StaleAfterIntervals = 10;

    private readonly Lock _gate = new();
    private ImmutableArray<NetworkSanction> _current = [];
    private long _started;
    private long _published;
    private DateTimeOffset? _loadedAt;
    private bool _noStorage;

    /// <summary>The sanction that applies to <paramref name="address"/> now: a block before a throttle; null for none.</summary>
    public NetworkSanction? Match(IPAddress? address)
    {
        if (address is null)
        {
            return null;
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        NetworkSanction? match = null;
        foreach (NetworkSanction sanction in _current)
        {
            if (sanction.IsInForceAt(now) && sanction.Network.Contains(address)
                && (match is null || (sanction.Action == NetworkSanctionAction.Block && match.Action != NetworkSanctionAction.Block)))
            {
                match = sanction;
            }
        }

        return match;
    }

    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        INetworkSanctionStore store = scope.Resolve<INetworkSanctionStore>();
        long ticket = Interlocked.Increment(ref _started);
        DateTimeOffset readAt = timeProvider.GetUtcNow();
        ImmutableArray<NetworkSanction> loaded = [.. await store.ListInForceAsync(readAt, cancellationToken)];
        lock (_gate)
        {
            // A reload that started before the one already published read an older list: drop it.
            if (ticket > _published)
            {
                _published = ticket;
                _current = loaded;
                _loadedAt = readAt;
            }
        }
    }

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        DateTimeOffset? loadedAt;
        lock (_gate)
        {
            loadedAt = _loadedAt;
        }

        HealthCheckResult result = Volatile.Read(ref _noStorage) ? HealthCheckResult.Healthy("No storage is configured, so there are no network sanctions.")
            : loadedAt is not { } at ? HealthCheckResult.Unhealthy("Network sanctions have not been loaded yet.")
            : timeProvider.GetUtcNow() - at > options.Value.SanctionRefreshInterval * StaleAfterIntervals ? HealthCheckResult.Unhealthy("Network sanctions have not been reloaded recently.")
            : HealthCheckResult.Healthy();
        return Task.FromResult(result);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await storage.Initialized.WaitAsync(stoppingToken);
        try
        {
            _ = scope.Resolve<INetworkSanctionStore>();
        }
        catch (DependencyResolutionException exception) when (exception.InnerException is ServiceNotConfiguredException)
        {
            Volatile.Write(ref _noStorage, true);
            LogNoStorage(logger);
            return;
        }

        using PeriodicTimer timer = new(options.Value.SanctionRefreshInterval, timeProvider);
        do
        {
            try
            {
                await RefreshAsync(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(exception, "Reloading network sanctions failed; the last loaded list stays in force.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(EventId = 3020, Level = LogLevel.Warning, Message = "No storage is configured, so network sanctions are not loaded.")]
    private static partial void LogNoStorage(ILogger logger);
}
