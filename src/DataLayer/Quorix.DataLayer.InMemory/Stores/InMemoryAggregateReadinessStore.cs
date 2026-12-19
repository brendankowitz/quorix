// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>
/// In-memory <see cref="IAggregateReadinessStore"/>. The database starts with every family ready (see
/// <see cref="InMemoryDatabase.ReadyFamilies"/>); a reset closes them like the Azure adapter's.
/// </summary>
public sealed class InMemoryAggregateReadinessStore(InMemoryDatabase database) : IAggregateReadinessStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<IReadOnlySet<AggregateFamily>> GetReadyAsync(CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult<IReadOnlySet<AggregateFamily>>(new HashSet<AggregateFamily>(_db.ReadyFamilies));
        }
    }

    public Task<long> GetEpochAsync(CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.ReadinessEpoch);
        }
    }

    public Task<AggregateResetState> GetResetStateAsync(CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(new AggregateResetState(_db.ReadinessEpoch, _db.ResetStartedAt is not null));
        }
    }

    public Task<RebuildPass?> BeginPassAsync(string job, DateTimeOffset at, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(job);
        lock (_db.Gate)
        {
            if (_db.ResetStartedAt is not null)
            {
                return Task.FromResult<RebuildPass?>(null);
            }

            if (!_db.RebuildPasses.TryGetValue(job, out (RebuildPass Pass, long Epoch) current) || current.Epoch != _db.ReadinessEpoch)
            {
                current = (new RebuildPass(Guid.NewGuid().ToString("N"), at) { Epoch = _db.ReadinessEpoch }, _db.ReadinessEpoch);
                _db.RebuildPasses[job] = current;
            }

            return Task.FromResult<RebuildPass?>(current.Pass);
        }
    }

    public Task RecordPassFailureAsync(string job, RebuildPass pass, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(job);
        ArgumentNullException.ThrowIfNull(pass);
        lock (_db.Gate)
        {
            if (_db.RebuildPasses.TryGetValue(job, out (RebuildPass Pass, long Epoch) current) && current.Pass.Id == pass.Id)
            {
                _db.RebuildPasses[job] = (current.Pass with { Failed = true }, current.Epoch);
            }

            return Task.CompletedTask;
        }
    }

    public Task<bool> FinishPassAsync(string job, RebuildPass pass, IReadOnlyCollection<AggregateFamily> families, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(job);
        ArgumentNullException.ThrowIfNull(pass);
        ArgumentNullException.ThrowIfNull(families);
        lock (_db.Gate)
        {
            // A pass that is no longer the one in progress (a reset ended it) proves nothing.
            if (!_db.RebuildPasses.TryGetValue(job, out (RebuildPass Pass, long Epoch) current) || current.Pass.Id != pass.Id)
            {
                return Task.FromResult(false);
            }

            _db.RebuildPasses.Remove(job);
            bool proved = !current.Pass.Failed && current.Epoch == _db.ReadinessEpoch && _db.ResetStartedAt is null;
            if (proved)
            {
                _db.ReadyFamilies.UnionWith(families);
            }

            return Task.FromResult(proved);
        }
    }

    public Task<DateTimeOffset> BeginResetAsync(DateTimeOffset at, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            if (_db.ResetStartedAt is not { } started)
            {
                started = at;
                _db.ResetStartedAt = at;
                _db.ResetCleared = false;
                _db.ReadinessEpoch++;
                _db.ReadyFamilies.Clear();
                _db.RebuildPasses.Clear();
            }

            return Task.FromResult(started);
        }
    }

    public Task<bool> ClearAggregatesAsync(CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            if (_db.ResetStartedAt is null)
            {
                throw new InvalidOperationException("The aggregates are cleared only during a reset.");
            }

            // Cleared on the first call of a reset only, as the Azure adapter deletes the table once: a later call (an
            // overlapping or repeated reset step) clears nothing, so rows recorded since, under the epoch moved on below,
            // are never deleted behind a completeness mark that vouches for them. A mark written in the epoch read
            // before the clearing vouches for nothing.
            if (!_db.ResetCleared)
            {
                _db.ClearAggregateRows();
                _db.ReadinessEpoch++;
                _db.ResetCleared = true;
            }

            return Task.FromResult(true);
        }
    }

    public Task EndResetAsync(CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            if (_db.ResetStartedAt is null)
            {
                return Task.CompletedTask;
            }

            if (!_db.ResetCleared)
            {
                throw new InvalidOperationException("The reset has not cleared the aggregates yet; it ends only once ClearAggregatesAsync returned true.");
            }

            _db.ResetStartedAt = null;
            _db.ResetCleared = false;
            return Task.CompletedTask;
        }
    }
}
