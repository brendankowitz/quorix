// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

public sealed class InMemoryModeratorStore(InMemoryDatabase database) : IModeratorStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<bool> AssignAsync(ModeratorAssignment assignment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        lock (_db.Gate)
        {
            return Task.FromResult(_db.Moderators.TryAdd(assignment.OwnerId, assignment));
        }
    }

    public Task<bool> RevokeAsync(QxId ownerId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.Moderators.Remove(ownerId));
        }
    }

    public Task<ModeratorAssignment?> GetAsync(QxId ownerId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.Moderators.GetValueOrDefault(ownerId));
        }
    }
}
