// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.Application.Aggregates;

/// <summary>
/// Whether an aggregate family is authoritative (<see cref="IAggregateReadinessStore"/>): its last rebuild pass completed,
/// or the database never held data written before the aggregates existed. Until then every reader and write-path check
/// of the family keeps its legacy path; writes maintain the family's rows either way, so no second backfill is needed.
/// </summary>
/// <remarks>
/// The answer is cached for <see cref="CacheFor"/> per process: a family opens (a pass completes) or closes (the
/// aggregates are dropped for a rebuild) at most that long before every reader follows. Thread-safe.
/// </remarks>
public sealed class AggregateReadiness(IAggregateReadinessStore store, TimeProvider timeProvider)
{
    /// <summary>How long one read of the ready families is used.</summary>
    public static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(30);

    private readonly Lock _gate = new();
    private (IReadOnlySet<AggregateFamily> Ready, DateTimeOffset ReadAt)? _cached;

    /// <summary>True when <paramref name="family"/> is authoritative.</summary>
    public async Task<bool> IsReadyAsync(AggregateFamily family, CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        lock (_gate)
        {
            if (_cached is { } cached && now - cached.ReadAt < CacheFor && now >= cached.ReadAt)
            {
                return cached.Ready.Contains(family);
            }
        }

        IReadOnlySet<AggregateFamily> ready = await store.GetReadyAsync(cancellationToken);
        lock (_gate)
        {
            _cached = (ready, now);
        }

        return ready.Contains(family);
    }
}
