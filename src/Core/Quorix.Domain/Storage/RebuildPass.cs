// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>
/// One full pass of a rebuild job over everything it rebuilds, identified by <paramref name="Id"/> (random per pass). A
/// job resumes a saved position only when it was saved in the same pass, so a pass that starts over (the aggregates
/// were reset, or the last pass finished) always starts from the beginning.
/// </summary>
/// <param name="Id">The pass.</param>
/// <param name="StartedAt">When the pass started.</param>
/// <param name="Failed">
/// True once an item of the pass failed on its own data (<see cref="IAggregateReadinessStore.RecordPassFailureAsync"/>):
/// kept with the pass across runs, so the pass that finishes does not make its families ready, and the next pass tries
/// every item again.
/// </param>
public sealed record RebuildPass(string Id, DateTimeOffset StartedAt, bool Failed = false)
{
    /// <summary>
    /// The reset epoch the pass began in (<see cref="IAggregateReadinessStore.GetEpochAsync"/>). Whatever the pass vouches
    /// for (a learning's completeness mark) carries it, so a pass that outlived a reset vouches for nothing.
    /// </summary>
    public long Epoch { get; init; }
}
