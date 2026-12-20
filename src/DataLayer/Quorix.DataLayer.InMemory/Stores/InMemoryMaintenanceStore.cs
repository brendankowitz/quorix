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
            return Task.FromResult(_db.PublishingPaused);
        }
    }

    public Task SetPublishingPausedAsync(bool paused, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            _db.PublishingPaused = paused;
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
}
