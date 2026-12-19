// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IJobCheckpointStore"/>.</summary>
public sealed class InMemoryJobCheckpointStore(InMemoryDatabase database) : IJobCheckpointStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<Versioned<string?>?> GetAsync(string job, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(job);
        lock (_db.Gate)
        {
            return Task.FromResult(_db.JobCheckpoints.TryGetValue(job, out (string? Position, VersionToken Token) saved)
                ? new Versioned<string?>(saved.Position, saved.Token)
                : null);
        }
    }

    public Task<ConditionalWriteResult> SaveAsync(string job, string? position, VersionToken? expected, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(job);
        lock (_db.Gate)
        {
            bool exists = _db.JobCheckpoints.TryGetValue(job, out (string? Position, VersionToken Token) saved);
            if (exists ? saved.Token != expected : expected is not null)
            {
                return Task.FromResult(ConditionalWriteResult.PreconditionFailed);
            }

            VersionToken token = _db.NextToken();
            _db.JobCheckpoints[job] = (position, token);
            return Task.FromResult(ConditionalWriteResult.Updated(token));
        }
    }

    public Task<VersionToken> RecordObligationAsync(string job, JobObligation obligation, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(job);
        ArgumentNullException.ThrowIfNull(obligation);
        lock (_db.Gate)
        {
            VersionToken version = _db.NextToken();
            _db.JobObligations[(job, obligation.Key)] = new Versioned<string>(obligation.Value, version);
            return Task.FromResult(version);
        }
    }

    public Task<Page<Versioned<JobObligation>>> ListObligationsAsync(string job, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(job);
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read(
                $"job-obligations:{job}",
                _db.JobObligations.Where(o => o.Key.Job == job).Select(o => (o.Key.Key, new Versioned<JobObligation>(new JobObligation(o.Key.Key, o.Value.Value), o.Value.Version))),
                limit,
                continuationToken));
        }
    }

    public Task<bool> SettleObligationAsync(string job, string key, VersionToken expected, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            bool settled = _db.JobObligations.TryGetValue((job, key), out Versioned<string>? stored)
                && stored.Version == expected
                && _db.JobObligations.Remove((job, key));
            return Task.FromResult(settled);
        }
    }
}
