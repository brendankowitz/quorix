// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Net;
using Autofac;
using Autofac.Core;
using Microsoft.Extensions.Options;
using Quorix.Api.Configuration;
using Quorix.Api.Hosting;
using Quorix.Domain.Network;
using Quorix.Domain.Storage;

namespace Quorix.Api.Abuse;

/// <summary>
/// This replica's copy of the network sanctions in force, reloaded every
/// <see cref="AbuseOptions.SanctionRefreshInterval"/> (and at once after a moderator changes one here),
/// so the check before authentication costs no storage call. If a reload fails the last good list stays
/// in force and the failure is logged; before the first load nothing is sanctioned (sanctions add
/// protection on top of authentication and quotas, which do not depend on this cache). The first load
/// waits for storage to be initialized, so a fresh account does not fail it; a host without storage
/// never loads.
/// </summary>
public sealed partial class NetworkSanctionCache(ILifetimeScope scope, StorageStartup storage, IOptions<AbuseOptions> options, TimeProvider timeProvider, ILogger<NetworkSanctionCache> logger)
    : BackgroundService
{
    private ImmutableArray<NetworkSanction> _current = [];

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
        _current = [.. await store.ListInForceAsync(timeProvider.GetUtcNow(), cancellationToken)];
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
