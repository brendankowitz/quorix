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
/// for; <see cref="By"/> is then the acceptance time, and the claim's own row settles it later.
/// </param>
public sealed record DueClaim(string Market, DateOnly Date, QxId ClaimId, VersionRef Thesis, DateTimeOffset? By = null, bool BindsIssuer = false)
{
    /// <summary>
    /// The deadline the retry windows are measured from: <see cref="By"/>, or the start of <see cref="Date"/> (UTC) on a
    /// row that does not carry it, which is never later than the deadline of a row not yet moved.
    /// </summary>
    public DateTimeOffset Deadline => By ?? new DateTimeOffset(Date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

    /// <summary>The same claim scheduled on <paramref name="day"/> instead, keeping its deadline.</summary>
    public DueClaim MovedTo(DateOnly day) => this with { Date = day, By = Deadline };
}
