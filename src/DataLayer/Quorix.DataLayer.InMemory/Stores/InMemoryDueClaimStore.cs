// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IDueClaimStore"/>.</summary>
public sealed class InMemoryDueClaimStore(InMemoryDatabase database) : IDueClaimStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task AddAsync(DueClaim due, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(due);
        OrderKeys.Market(due.Market);
        lock (_db.Gate)
        {
            _db.Due[(due.Market, due.Date, due.ClaimId)] = due;
        }

        return Task.CompletedTask;
    }

    public Task<Page<DueClaim>> ListAsync(string market, DateOnly day, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        OrderKeys.Market(market);
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read(
                $"due:{market}:{day.DayNumber}",
                _db.Due.Where(d => d.Key.Market == market && d.Key.Day == day).Select(d => (d.Key.Claim.ToString(), d.Value)),
                limit,
                continuationToken));
        }
    }

    public Task RemoveAsync(string market, DateOnly day, QxId claimId, CancellationToken cancellationToken)
    {
        OrderKeys.Market(market);
        lock (_db.Gate)
        {
            _db.Due.Remove((market, day, claimId));
        }

        return Task.CompletedTask;
    }
}
