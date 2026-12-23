// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>
/// The latest computed leaderboard. Storage contract: one row holds the whole board, so a reader sees all of one run
/// or all of another, never a mix. A projection: a lost board is computed again by the next run.
/// </summary>
public interface ILeaderboardStore
{
    /// <summary>
    /// The stored peer-score board; null when none has been computed, or when the one stored is in a form this version
    /// does not know (written before or after a change of its layout), until the next run replaces it.
    /// </summary>
    /// <exception cref="InvalidDataException">The stored board is damaged; saving a newer one repairs it.</exception>
    Task<PeerLeaderboard?> GetPeerAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Replaces the stored board if <paramref name="board"/> was computed later. Returns false, changing nothing, when
    /// the stored one is as recent or newer, whatever its form: of two overlapping runs the later one's board stays.
    /// </summary>
    Task<bool> TrySavePeerAsync(PeerLeaderboard board, CancellationToken cancellationToken);
}
