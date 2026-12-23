// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="ILeaderboardStore"/>.</summary>
public sealed class InMemoryLeaderboardStore(InMemoryDatabase database) : ILeaderboardStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<PeerLeaderboard?> GetPeerAsync(CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.PeerLeaderboard);
        }
    }

    public Task<bool> TrySavePeerAsync(PeerLeaderboard board, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(board);
        lock (_db.Gate)
        {
            if (_db.PeerLeaderboard is { } stored && stored.ComputedAt >= board.ComputedAt)
            {
                return Task.FromResult(false);
            }

            _db.PeerLeaderboard = board;
            return Task.FromResult(true);
        }
    }
}
