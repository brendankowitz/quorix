// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Reads;

/// <summary>A trusted verifier's role and record.</summary>
/// <param name="State"><c>active</c>, <c>paused</c> or, for a former verifier, <c>revoked</c>.</param>
/// <param name="Since">When it entered that state.</param>
/// <param name="Reason">The reason code of that change, one of <see cref="Verifiers.VerifierReasonCodes"/>.</param>
/// <param name="Scored">Its reports scored by an official result, the latest that its accuracy is judged over.</param>
/// <param name="AccuracyBps">The share of them that was right, in basis points; null when none is scored.</param>
/// <param name="NoShows">Deadlines missed in the days no-shows are counted over.</param>
public sealed record VerifierStanding(string State, DateTimeOffset Since, string Reason, int Scored, int? AccuracyBps, int NoShows);
