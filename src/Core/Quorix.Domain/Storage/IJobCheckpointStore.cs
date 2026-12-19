// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>
/// Where a scheduled job that walks a large list resumes on its next run. A run reads the checkpoint, does one
/// bounded page, and saves the next position with the token it read; of two overlapping runs, the second save
/// fails and that run stops, so the position never moves backwards. A job can also keep obligations: items it
/// must finish even if a run stops part way. Storage contract: one row per job, and one row per obligation in a
/// partition of the job's own.
/// </summary>
public interface IJobCheckpointStore
{
    /// <summary>The saved position (null when the walk is at its start) with its token, or null when nothing was ever saved.</summary>
    Task<Versioned<string?>?> GetAsync(string job, CancellationToken cancellationToken);

    /// <summary>
    /// Saves <paramref name="position"/> (null: start again next time) if the stored token is still
    /// <paramref name="expected"/> (null: only if nothing is saved yet).
    /// </summary>
    Task<ConditionalWriteResult> SaveAsync(string job, string? position, VersionToken? expected, CancellationToken cancellationToken);

    /// <summary>Records (or overwrites) an obligation of <paramref name="job"/>; returns the row's new version.</summary>
    Task<VersionToken> RecordObligationAsync(string job, JobObligation obligation, CancellationToken cancellationToken);

    /// <summary>One page of the job's obligations in key order, each with its version.</summary>
    /// <exception cref="ArgumentException"><paramref name="continuationToken"/> is not one this list returned.</exception>
    Task<Page<Versioned<JobObligation>>> ListObligationsAsync(string job, int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>
    /// Removes the obligation if it is still at <paramref name="expected"/>. Returns false when it was recorded
    /// again since or is gone, so of two runs that read the same obligation only one settles it, and an obligation
    /// another run recorded again is never removed by a run that read the earlier one.
    /// </summary>
    Task<bool> SettleObligationAsync(string job, string key, VersionToken expected, CancellationToken cancellationToken);
}
