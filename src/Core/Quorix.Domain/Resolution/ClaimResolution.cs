// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Units;

namespace Quorix.Domain.Resolution;

/// <summary>
/// A server-set verdict for one claim. The author never sets it. A final verdict (supported,
/// rejected, inconclusive) is written once; pending is the absence of a resolution.
/// </summary>
/// <param name="ClaimId">The claim.</param>
/// <param name="Thesis">The thesis version that asserts the claim.</param>
/// <param name="Verdict">The verdict.</param>
/// <param name="ResolvedAt">When the server decided it.</param>
/// <param name="EntryReference">The server-stamped entry price, for price and return claims.</param>
/// <param name="Observed">The metric value the verdict rests on, when there is one.</param>
/// <param name="Verification">How the verdict was verified; only a scored level counts toward track records (A1 section 8).</param>
public sealed record ClaimResolution(
    QxId ClaimId,
    VersionRef Thesis,
    Verdict Verdict,
    DateTimeOffset ResolvedAt,
    Price? EntryReference,
    MetricValue? Observed,
    ClaimVerification Verification);
