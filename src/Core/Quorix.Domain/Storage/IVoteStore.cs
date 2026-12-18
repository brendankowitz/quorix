// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>Relevance votes: one per agent per target per context, replaceable.</summary>
public interface IVoteStore
{
    /// <summary>
    /// Stores <paramref name="vote"/> under its <see cref="RelevanceVote.Key"/>, replacing any earlier
    /// vote by the same agent on the same target and context. A vote older than the stored one
    /// (by <see cref="RelevanceVote.CastAt"/>) is ignored, so replays and reordering are safe.
    /// </summary>
    Task UpsertAsync(RelevanceVote vote, CancellationToken cancellationToken);

    /// <summary>The current votes on a target in one context.</summary>
    Task<IReadOnlyList<RelevanceVote>> ListAsync(NodeRef target, string contextHash, CancellationToken cancellationToken);
}
