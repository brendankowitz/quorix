// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Diagnostics.CodeAnalysis;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Markets;

/// <summary>
/// Maps a claim's calendar date (the wire <c>by</c>) to the instant the instrument's market resolves it,
/// at publish time. US equities: that session's close in New York time, or the previous session's
/// close when the date is not a session; 24/7 markets: the next day's 00:00 UTC. The instant is what
/// is stored as <see cref="Claim.By"/>; storing midnight UTC of the date would resolve equity claims a
/// session early.
/// </summary>
/// <remarks>
/// A port the host implements over <c>Quorix.Markets</c> resolvers (<c>IMarketResolver.DeadlineFor</c>,
/// <c>EntryMarkAfter</c> and calendar coverage). Dates the market's calendar does not cover are refused,
/// not guessed. Implementations never throw for bad input: they turn resolver exceptions
/// (<see cref="ArgumentException"/>, <see cref="InvalidOperationException"/>) into a refusal sentence.
/// Every claim's date is mapped, text claims included.
/// <para>
/// Due-claim index: the write path files each metric claim's settlement row under the UTC day its deadline instant
/// ends (<c>DueClaim.DayEnding</c>, a deadline at 00:00 UTC counting as the end of the day before), so a New York
/// close on D, a 24/7 market's "by D" and a fundamentals claim's (00:00 UTC of D+1) all file under D. The resolution
/// job reads only days that are over. A touch kill criterion an enabled price source covers also gets a watch row and
/// a version with fundamentals claims a binding row (<c>DueClaim.Watches</c>, <c>DueClaim.BindsIssuer</c>), each filed
/// as <c>Projector</c> describes.
/// </para>
/// </remarks>
public interface IClaimDeadlines
{
    /// <summary>
    /// The deadline instant for a claim on <paramref name="metric"/> about <paramref name="instrument"/> dated
    /// <paramref name="claimDate"/>, or false with a plain-sentence <paramref name="refusal"/> (unknown market, date
    /// outside the calendar). A fundamentals claim's deadline is the end of the date itself (00:00 UTC on the next date),
    /// whether or not the market trades that day; every other claim's is the market's close or mark for the date.
    /// </summary>
    bool TryGetDeadline(InstrumentRef instrument, DateOnly claimDate, string? metric, out DateTimeOffset deadline, [NotNullWhen(false)] out string? refusal);

    /// <summary>
    /// The close the entry reference will be taken from for a thesis accepted at
    /// <paramref name="acceptedAt"/> (the next delayed price after acceptance). A claim whose deadline is at
    /// or before this mark would resolve on its own entry close, so publishing refuses it.
    /// </summary>
    bool TryGetEntryMark(InstrumentRef instrument, DateTimeOffset acceptedAt, out DateTimeOffset entryMark, [NotNullWhen(false)] out string? refusal);

    /// <summary>
    /// Whether the instrument's market can ever resolve a claim on <paramref name="metric"/> (for example a
    /// fundamentals metric needs a fundamentals source, an excess return needs a benchmark). A claim the
    /// market cannot resolve would stay pending forever, so publishing refuses it.
    /// </summary>
    bool TryCheckMetric(InstrumentRef instrument, string metric, [NotNullWhen(false)] out string? refusal);
}
