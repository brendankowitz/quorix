// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>The resolution schedule: claims due per market and date.</summary>
public interface IDueClaimStore
{
    /// <summary>Schedules a claim. Idempotent on (market, date, <see cref="DueClaim.Key"/>): a later add replaces the row.</summary>
    Task AddAsync(DueClaim due, CancellationToken cancellationToken);

    /// <summary>
    /// The rows of <paramref name="market"/> on <paramref name="day"/> that are due by <paramref name="dueBy"/>. On a
    /// day that ended by then (<see cref="DueClaim.DayEnded"/>) that is every row; on a
    /// later day it is only the rows whose <see cref="DueClaim.By"/> is at or before <paramref name="dueBy"/>, so a row
    /// without one is listed once its day has ended (<see cref="DueClaim.IsDueBy"/>). The store filters, so rows not due yet cost no reads.
    /// </summary>
    Task<Page<DueClaim>> ListAsync(string market, DateOnly day, DateTimeOffset dueBy, int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>
    /// Removes the row with <paramref name="due"/>'s market, date and <see cref="DueClaim.Key"/>; the claim's other
    /// row (settlement or binding) stays. Idempotent: removing an absent entry succeeds.
    /// </summary>
    Task RemoveAsync(DueClaim due, CancellationToken cancellationToken);
}
