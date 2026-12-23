// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="ILeaderboardStore"/> over the <c>Leaderboards</c> table: one partition per board (<c>peer</c>) with one
/// row, <c>current</c>, replaced with If-Match only by a board computed later.
/// </summary>
/// <param name="tables">The account's tables.</param>
/// <param name="peerPartition">The peer-score board's partition; tests pass their own so that they do not share one row.</param>
public sealed class AzureLeaderboardStore(StorageTables tables, string peerPartition = AzureLeaderboardStore.PeerPartition) : ILeaderboardStore
{
    /// <summary>The peer-score board's partition.</summary>
    public const string PeerPartition = "peer";

    /// <summary>The one row of a board's partition.</summary>
    public const string CurrentRow = "current";

    private const int MaxAttempts = 8;

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<PeerLeaderboard?> GetPeerAsync(CancellationToken cancellationToken) =>
        await _tables.Leaderboards.GetAsync(peerPartition, CurrentRow, cancellationToken) is { } row ? LeaderboardEntities.ReadPeer(row) : null;

    public async Task<bool> TrySavePeerAsync(PeerLeaderboard board, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(board);
        TableEntity row = LeaderboardEntities.Write(peerPartition, CurrentRow, board);
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            // The time is read on its own, whatever the form of the rest; a row without one is damaged, and replaced.
            TableEntity? stored = await _tables.Leaderboards.GetAsync(peerPartition, CurrentRow, cancellationToken);
            if (stored is not null && LeaderboardEntities.ComputedAt(stored) >= board.ComputedAt)
            {
                return false;
            }

            ConditionalWriteResult saved = await _tables.Leaderboards.SaveAsync(row, stored?.Token(), cancellationToken);
            if (saved.Status == ConditionalWriteStatus.Updated)
            {
                return true;
            }
        }

        throw new InvalidOperationException($"The leaderboard row kept changing over {MaxAttempts} attempts; the next run saves its own.");
    }
}
