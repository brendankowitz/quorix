// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>
/// Which aggregate families are authoritative, and the rebuild passes in progress. Both are kept beside the aggregates
/// themselves, so deleting the aggregates also closes every family and ends every pass: the next rebuild run starts a
/// new pass from the beginning, and readers fall back to their legacy paths until it completes.
/// </summary>
public interface IAggregateReadinessStore
{
    /// <summary>The families whose last rebuild pass completed.</summary>
    Task<IReadOnlySet<AggregateFamily>> GetReadyAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The pass of <paramref name="job"/> in progress, or a new one started at <paramref name="at"/> when none is
    /// (insert-if-absent, so two runs starting together get the same pass).
    /// </summary>
    Task<RebuildPass> BeginPassAsync(string job, DateTimeOffset at, CancellationToken cancellationToken);

    /// <summary>
    /// Records that <paramref name="pass"/> of <paramref name="job"/> completed: if it is still the pass in progress (the
    /// aggregates were not dropped meanwhile), marks <paramref name="families"/> ready and then ends the pass, so the
    /// job's next run starts a new one. A pass that is no longer in progress changes nothing.
    /// </summary>
    Task FinishPassAsync(string job, RebuildPass pass, IReadOnlyCollection<AggregateFamily> families, CancellationToken cancellationToken);
}
