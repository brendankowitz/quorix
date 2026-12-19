// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>
/// Where a scheduled job that walks a large list resumes on its next run. A run reads the checkpoint, does one
/// bounded page, and saves the next position with the token it read; of two overlapping runs, the second save
/// fails and that run stops, so the position never moves backwards. Storage contract: one row per job.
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
}
