// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Fakes;

/// <summary>The host's maintenance store, with hooks that run inside a read of the pause and after a hold of the lease, as slow answers would.</summary>
internal sealed class HookedMaintenanceStore(Func<IMaintenanceStore> inner) : IMaintenanceStore
{
    public Action? OnRead { get; set; }

    public Action? OnLease { get; set; }

    public async Task<bool> IsPublishingPausedAsync(CancellationToken cancellationToken)
    {
        bool paused = await inner().IsPublishingPausedAsync(cancellationToken);
        OnRead?.Invoke();
        return paused;
    }

    public Task<string?> GetPublishingPauseAsync(CancellationToken cancellationToken) => inner().GetPublishingPauseAsync(cancellationToken);

    public Task SetPublishingPausedAsync(bool paused, CancellationToken cancellationToken) => inner().SetPublishingPausedAsync(paused, cancellationToken);

    public Task<AggregateClearing> ClearAggregatesAsync(int max, string? continuationToken, CancellationToken cancellationToken) =>
        inner().ClearAggregatesAsync(max, continuationToken, cancellationToken);

    public async Task<bool> TryHoldRebuildLeaseAsync(string owner, DateTimeOffset now, TimeSpan duration, CancellationToken cancellationToken)
    {
        bool held = await inner().TryHoldRebuildLeaseAsync(owner, now, duration, cancellationToken);
        OnLease?.Invoke();
        return held;
    }

    public Task ReleaseRebuildLeaseAsync(string owner, CancellationToken cancellationToken) => inner().ReleaseRebuildLeaseAsync(owner, cancellationToken);
}
