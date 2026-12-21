// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

public sealed class InMemoryModeratorStore(InMemoryDatabase database) : IModeratorStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<ModeratorWrite> ApplyAsync(ModeratorRoleChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        lock (_db.Gate)
        {
            if (!_db.Moderators.TryGetValue(change.OwnerId, out ModeratorRoleChange? last))
            {
                _db.Moderators[change.OwnerId] = change;
                return Task.FromResult(change.Moderator ? ModeratorWrite.Applied : ModeratorWrite.Unchanged);
            }

            if (change.Order < last.Order || (change.Order == last.Order && change.Moderator != last.Moderator))
            {
                return Task.FromResult(ModeratorWrite.Stale);
            }

            if (change.Moderator == last.Moderator)
            {
                // The same role: who set it first and when are kept, the order moves on.
                _db.Moderators[change.OwnerId] = new ModeratorRoleChange(last.OwnerId, last.Moderator, last.ChangedBy, last.ChangedAt, change.Order);
                return Task.FromResult(ModeratorWrite.Unchanged);
            }

            _db.Moderators[change.OwnerId] = change;
            return Task.FromResult(ModeratorWrite.Applied);
        }
    }

    public Task<ModeratorAssignment?> GetAsync(QxId ownerId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.Moderators.TryGetValue(ownerId, out ModeratorRoleChange? last) && last.Moderator
                ? new ModeratorAssignment(ownerId, last.ChangedBy, last.ChangedAt)
                : null);
        }
    }
}
