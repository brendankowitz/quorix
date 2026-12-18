// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;

namespace Quorix.Markets;

/// <summary>
/// Delayed closes for instruments from one provider. A licensed vendor plugs in by implementing this
/// interface in its own project; nothing else in Quorix knows the vendor.
/// </summary>
public interface IPriceSource
{
    /// <summary>The provider's name, recorded with every reference price.</summary>
    string Provider { get; }

    /// <summary>What the provider's licence allows.</summary>
    PriceLicence Licence { get; }

    /// <summary>
    /// Closes from <paramref name="first"/> to <paramref name="last"/> inclusive, oldest first, one per
    /// session, each stamped with the calendar's close instant for its session. For a round-the-clock market a
    /// close dated D is the D 00:00 UTC mark, which is the close of the D-1 daily candle.
    /// </summary>
    Task<IReadOnlyList<PriceObservation>> GetClosesAsync(InstrumentRef instrument, DateTimeOffset first, DateTimeOffset last, CancellationToken cancellationToken);

    /// <summary>
    /// The time through which every close for the instrument is available (the watermark). It describes
    /// the data, not the wall clock. Read it before reading closes: a close that arrives in between can
    /// only make the data more complete than the watermark claims.
    /// </summary>
    Task<DateTimeOffset> GetDataCompleteThroughAsync(InstrumentRef instrument, CancellationToken cancellationToken);
}
