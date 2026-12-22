// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;

namespace Quorix.Markets;

/// <summary>
/// Closes for instruments from one registered source. A source plugs in by implementing this interface in its own
/// project; nothing else in Quorix knows the source.
/// </summary>
public interface IPriceSource
{
    /// <summary>The registered source, recorded with every official value it supplied.</summary>
    DataSource Source { get; }

    /// <summary>What the source's terms allow.</summary>
    PriceLicence Licence { get; }

    /// <summary>
    /// False when the source's flag is off. A disabled source resolves nothing: its claims become
    /// <see cref="ResolutionOutcome.Unavailable"/> (A1 section 7), and nothing is fetched from it.
    /// </summary>
    bool Enabled { get; }

    /// <summary>
    /// True when a session the calendar expects but the source has no close for is a genuine halt of the instrument
    /// (the source reports halts, so a missing close is never missing data). Only then may the entry be the first
    /// close after a halt, and may a verdict rest on a series with a gap. False by default: a source that cannot tell a
    /// halt from a missing close leaves the claim pending until the close appears.
    /// </summary>
    bool ConfirmsHalts => false;

    /// <summary>True when the source publishes closes for the instrument at all; a pure check, no I/O.</summary>
    bool Covers(InstrumentRef instrument);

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
