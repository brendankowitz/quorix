// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>The resolution schedule: claims due per market and date.</summary>
public interface IDueClaimStore
{
    /// <summary>Schedules a claim. Idempotent on (market, date, <see cref="DueClaim.Key"/>): a later add replaces the row.</summary>
    Task AddAsync(DueClaim due, CancellationToken cancellationToken);

    /// <summary>The rows of <paramref name="market"/> on <paramref name="day"/>, a page at a time.</summary>
    Task<Page<DueClaim>> ListAsync(string market, DateOnly day, int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>
    /// Removes the row with <paramref name="due"/>'s market, date and <see cref="DueClaim.Key"/>; the claim's other
    /// row (settlement or binding) stays. Idempotent: removing an absent entry succeeds.
    /// </summary>
    Task RemoveAsync(DueClaim due, CancellationToken cancellationToken);
}
