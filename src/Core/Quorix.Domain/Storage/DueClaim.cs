// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>A claim to resolve on a market date (partitioned by market and date).</summary>
/// <param name="Market">The claim's market.</param>
/// <param name="Date">
/// The UTC day after whose end the claim is next looked at: the day its deadline falls in, a deadline at 00:00 UTC
/// counting as the end of the day before (<see cref="DayEnding"/>), or a later day it was moved to. The job reads only
/// days that are over, so every row it lists is due.
/// </param>
/// <param name="ClaimId">The claim.</param>
/// <param name="Thesis">The thesis version the claim belongs to.</param>
/// <param name="By">
/// The claim's deadline, kept when the resolution job moves the claim to a later day so every retry window is measured
/// from it. Null on rows scheduled before the deadline was stored with them.
/// </param>
/// <param name="BindsIssuer">
/// True for a row that asks the job, near the thesis's acceptance, to bind the issuer its fundamentals claims are read
/// for; <see cref="By"/> is then the acceptance time. It is a separate row (<see cref="Key"/>) with its own lifecycle:
/// the claim's own row settles the claim, and finishing the binding never touches it.
/// </param>
/// <param name="Watches">
/// True for a row that looks at a touch kill criterion before its deadline, daily from the day after acceptance, so it
/// takes effect when met rather than at the deadline; <see cref="By"/> is the criterion's deadline. It is a separate
/// row (<see cref="Key"/>), listed apart from the rows that are due (<see cref="IDueClaimStore.ListWatchesAsync"/>),
/// and it is never filed on or after the day the settlement row is filed on, so the deadline still decides an unmet
/// criterion.
/// </param>
public sealed record DueClaim(string Market, DateOnly Date, QxId ClaimId, VersionRef Thesis, DateTimeOffset? By = null, bool BindsIssuer = false, bool Watches = false)
{
    /// <summary>
    /// The deadline the retry windows are measured from: <see cref="By"/>, or the start of <see cref="Date"/> (UTC) on a
    /// row that does not carry it, which is never later than the deadline of a row not yet moved.
    /// </summary>
    public DateTimeOffset Deadline => By ?? new DateTimeOffset(Date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

    /// <summary>The suffix that sets a binding row's key apart from its claim's settlement row.</summary>
    public const string BindSuffix = ":bind";

    /// <summary>The suffix that sets a watch row's key apart from its claim's settlement row.</summary>
    public const string WatchSuffix = ":watch";

    /// <summary>
    /// The row's key within its market and day: the claim ID for the settlement row, and the claim ID with
    /// <see cref="BindSuffix"/> for a binding row or <see cref="WatchSuffix"/> for a watch row, so they never replace or
    /// remove each other.
    /// </summary>
    public string Key => BindsIssuer ? ClaimId + BindSuffix : Watches ? ClaimId + WatchSuffix : ClaimId.ToString();

    /// <summary>The claim's settlement row, filed on the day its deadline ends, before any retry moved it.</summary>
    public DueClaim Settlement => new(Market, DayEnding(Deadline), ClaimId, Thesis, Deadline);

    /// <summary>
    /// The UTC day whose end is the first at or after <paramref name="at"/>: a claim due then is filed on it, so it is
    /// read once that day is over and never before it is due. A deadline at 00:00 UTC is the end of the day before.
    /// </summary>
    public static DateOnly DayEnding(DateTimeOffset at) => DateOnly.FromDateTime(at.UtcDateTime.AddTicks(-1));

    /// <summary>The same claim scheduled on <paramref name="day"/> instead, keeping its deadline.</summary>
    public DueClaim MovedTo(DateOnly day) => this with { Date = day, By = Deadline };
}
