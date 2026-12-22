// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Resolution;

/// <summary>
/// The resolution job's latest look at a claim with no official verdict yet. Reads use it to show which level the
/// claim can really reach without asking a data source themselves: a source that covers the market and metric may still
/// not know the instrument (an unknown ticker, a fund without company facts).
/// </summary>
/// <param name="ClaimId">The claim.</param>
/// <param name="Result">What the job found.</param>
/// <param name="CheckedAt">When.</param>
public sealed record ClaimCheck(QxId ClaimId, ClaimCheckResult Result, DateTimeOffset CheckedAt);
