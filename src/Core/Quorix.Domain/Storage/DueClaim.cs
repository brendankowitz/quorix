// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>A claim to resolve on a market date (partitioned by market and date).</summary>
/// <param name="Market">The claim's market.</param>
/// <param name="Date">The day the claim is next looked at: the UTC date of its deadline, or a later day it was moved to.</param>
/// <param name="ClaimId">The claim.</param>
/// <param name="Thesis">The thesis version the claim belongs to.</param>
/// <param name="By">
/// The claim's deadline, kept when the resolution job moves the claim to a later day so every retry window is measured
/// from it, and so a claim not due yet is passed over without reading its thesis. Null on rows scheduled before the
/// deadline was stored with them.
/// </param>
/// <param name="BindsIssuer">
/// True for a row that asks the job, near the thesis's acceptance, to bind the issuer its fundamentals claims are read
/// for; <see cref="By"/> is then the acceptance time. It is a separate row (<see cref="Key"/>) with its own lifecycle:
/// the claim's own row settles the claim, and finishing the binding never touches it.
/// </param>
public sealed record DueClaim(string Market, DateOnly Date, QxId ClaimId, VersionRef Thesis, DateTimeOffset? By = null, bool BindsIssuer = false)
{
    /// <summary>
    /// The deadline the retry windows are measured from: <see cref="By"/>, or the start of <see cref="Date"/> (UTC) on a
    /// row that does not carry it, which is never later than the deadline of a row not yet moved.
    /// </summary>
    public DateTimeOffset Deadline => By ?? new DateTimeOffset(Date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

    /// <summary>The suffix that sets a binding row's key apart from its claim's settlement row.</summary>
    public const string BindSuffix = ":bind";

    /// <summary>
    /// The row's key within its market and day: the claim ID for the settlement row, and the claim ID with
    /// <see cref="BindSuffix"/> for a binding row, so the two never replace or remove each other.
    /// </summary>
    public string Key => BindsIssuer ? ClaimId + BindSuffix : ClaimId.ToString();

    /// <summary>
    /// Whether the row is due by <paramref name="at"/>, as <see cref="IDueClaimStore.ListAsync"/> lists it: every row of a
    /// day that has ended, and on a later day a row whose <see cref="By"/> has passed.
    /// </summary>
    public bool IsDueBy(DateTimeOffset at) => DayEnded(Date, at) || By <= at;

    /// <summary>Whether <paramref name="day"/> (UTC) ended at or before <paramref name="at"/>.</summary>
    public static bool DayEnded(DateOnly day, DateTimeOffset at) =>
        new DateTimeOffset(day.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) <= at;

    /// <summary>The same claim scheduled on <paramref name="day"/> instead, keeping its deadline.</summary>
    public DueClaim MovedTo(DateOnly day) => this with { Date = day, By = Deadline };
}
