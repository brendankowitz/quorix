// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>The resolution schedule: claims due per market and date.</summary>
public interface IDueClaimStore
{
    /// <summary>Schedules a claim. Idempotent on (market, date, <see cref="DueClaim.Key"/>): a later add replaces the row.</summary>
    Task AddAsync(DueClaim due, CancellationToken cancellationToken);

    /// <summary>
    /// The rows of <paramref name="market"/> filed on any day before <paramref name="before"/>, oldest day first (then by
    /// <see cref="DueClaim.Key"/>), a page at a time, however far back they go: one ordered range over the market's
    /// days, so a row can never age out of what is read. Another market's rows are never listed, even one whose code
    /// starts with this one's. Watch rows (<see cref="DueClaim.Watches"/>) are not listed here. A page may be empty while
    /// more follow.
    /// </summary>
    Task<Page<DueClaim>> ListAsync(string market, DateOnly before, int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>
    /// The watch rows (<see cref="DueClaim.Watches"/>) of <paramref name="market"/> filed on any day before
    /// <paramref name="before"/>, in the same order and with the same guarantees as <see cref="ListAsync"/>, which never
    /// lists them, so a reader can take every due row before any watch row.
    /// </summary>
    Task<Page<DueClaim>> ListWatchesAsync(string market, DateOnly before, int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>
    /// Removes the row with <paramref name="due"/>'s market, date and <see cref="DueClaim.Key"/>; the claim's other
    /// rows (settlement, binding, watch) stay. Idempotent: removing an absent entry succeeds.
    /// </summary>
    Task RemoveAsync(DueClaim due, CancellationToken cancellationToken);
}
