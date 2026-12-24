// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IMaintenanceStore"/>.</summary>
public sealed class InMemoryMaintenanceStore(InMemoryDatabase database) : IMaintenanceStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<bool> IsPublishingPausedAsync(CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.PublishingPause is not null);
        }
    }

    public Task<string?> GetPublishingPauseAsync(CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.PublishingPause);
        }
    }

    public Task SetPublishingPausedAsync(bool paused, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            _db.PublishingPause = paused ? _db.PublishingPause ?? Guid.NewGuid().ToString("N") : null;
            return Task.CompletedTask;
        }
    }

    public Task<AggregateClearing> ClearAggregatesAsync(int max, string? continuationToken, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(max, 1);
        lock (_db.Gate)
        {
            // Every call deletes from the start, so the token only says that rows may remain.
            int deleted = _db.ClearAggregateRows(max);
            return Task.FromResult(new AggregateClearing(deleted, _db.AggregateRowCount > 0 ? "more" : null));
        }
    }

    public Task<bool> TryHoldRebuildLeaseAsync(string owner, DateTimeOffset now, TimeSpan duration, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(owner);
        lock (_db.Gate)
        {
            if (_db.RebuildLease is { } held && held.Owner != owner && held.Until > now)
            {
                return Task.FromResult(false);
            }

            _db.RebuildLease = (owner, now + duration);
            return Task.FromResult(true);
        }
    }

    public Task ReleaseRebuildLeaseAsync(string owner, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            if (_db.RebuildLease?.Owner == owner)
            {
                _db.RebuildLease = null;
            }

            return Task.CompletedTask;
        }
    }
}
