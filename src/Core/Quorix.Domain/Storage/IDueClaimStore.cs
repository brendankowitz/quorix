// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>The resolution schedule: claims due per market and date.</summary>
public interface IDueClaimStore
{
    /// <summary>Schedules a claim. Idempotent on (market, date, claim).</summary>
    Task AddAsync(DueClaim due, CancellationToken cancellationToken);

    /// <summary>Claims due in <paramref name="market"/> on <paramref name="day"/>.</summary>
    Task<IReadOnlyList<DueClaim>> ListAsync(string market, DateOnly day, CancellationToken cancellationToken);

    /// <summary>Removes a resolved claim from the schedule. Idempotent: removing an absent entry succeeds.</summary>
    Task RemoveAsync(string market, DateOnly day, QxId claimId, CancellationToken cancellationToken);
}
