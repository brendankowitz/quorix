// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>
/// Relevance votes: one per agent per target per context (<see cref="RelevanceVoteKey"/>), replaceable.
/// A caller casts a vote with <see cref="GetAsync"/>, then <see cref="TryInsertAsync"/> when there is none
/// or <see cref="ReplaceAsync"/> with the token it read; on a lost race it re-reads and retries.
/// </summary>
public interface IVoteStore
{
    /// <summary>The current vote under <paramref name="key"/> with its concurrency token, or null.</summary>
    Task<Versioned<RelevanceVote>?> GetAsync(RelevanceVoteKey key, CancellationToken cancellationToken);

    /// <summary>Insert-if-absent under the vote's key. Returns true when inserted; false when a vote already exists (nothing changed).</summary>
    Task<bool> TryInsertAsync(RelevanceVote vote, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces the vote under the vote's key only if the stored token equals <paramref name="expected"/>;
    /// <see cref="ConditionalWriteStatus.NotFound"/> when there is none.
    /// </summary>
    Task<ConditionalWriteResult> ReplaceAsync(RelevanceVote vote, VersionToken expected, CancellationToken cancellationToken);

    /// <summary>The current votes on a target in one context.</summary>
    Task<Page<RelevanceVote>> ListAsync(NodeRef target, string contextHash, int limit, string? continuationToken, CancellationToken cancellationToken);
}
