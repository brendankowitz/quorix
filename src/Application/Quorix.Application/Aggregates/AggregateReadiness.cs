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
    private (IReadOnlySet<AggregateFamily> Ready, long Epoch, DateTimeOffset ReadAt)? _cached;

    /// <summary>True when <paramref name="family"/> is authoritative.</summary>
    public async Task<bool> IsReadyAsync(AggregateFamily family, CancellationToken cancellationToken) =>
        (await ReadAsync(cancellationToken)).Ready.Contains(family);

    /// <summary>
    /// The reset epoch the ready families were read in (<see cref="IAggregateReadinessStore.GetEpochAsync"/>): a learning's
    /// completeness mark vouches for its tallies only when written in it.
    /// </summary>
    public async Task<long> GetEpochAsync(CancellationToken cancellationToken) =>
        (await ReadAsync(cancellationToken)).Epoch;

    /// <summary>
    /// The reset epoch as stored now, uncached: what a learning's completeness mark is checked against, so a mark that a
    /// reset's clearing made stale is refused at once rather than after <see cref="CacheFor"/>.
    /// </summary>
    public Task<long> GetCurrentEpochAsync(CancellationToken cancellationToken) => store.GetEpochAsync(cancellationToken);

    /// <summary>
    /// The reset epoch and whether a reset is in progress, as stored now, uncached: while one is, the aggregates may be
    /// deleted at any moment, so a read that must not fail reads nothing of them.
    /// </summary>
    public Task<AggregateResetState> GetResetStateAsync(CancellationToken cancellationToken) => store.GetResetStateAsync(cancellationToken);

    private async Task<(IReadOnlySet<AggregateFamily> Ready, long Epoch)> ReadAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        lock (_gate)
        {
            if (_cached is { } cached && now - cached.ReadAt < CacheFor && now >= cached.ReadAt)
            {
                return (cached.Ready, cached.Epoch);
            }
        }

        // The epoch first: a reset between the two reads leaves an older epoch beside an emptier ready set, which
        // only refuses more.
        long epoch = await store.GetEpochAsync(cancellationToken);
        IReadOnlySet<AggregateFamily> ready = await store.GetReadyAsync(cancellationToken);
        lock (_gate)
        {
            _cached = (ready, epoch, now);
        }

        return (ready, epoch);
    }
}
