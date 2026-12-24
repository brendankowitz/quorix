// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Resolution;

/// <summary>One thing a verifier's record counts: a report scored by an official result, or a missed deadline.</summary>
/// <param name="AgentId">The verifier.</param>
/// <param name="ClaimId">The claim.</param>
/// <param name="At">When the official result was recorded, or the deadline missed.</param>
/// <param name="Right">Whether the scored report was right; null for a missed deadline.</param>
public sealed record VerifierMark(QxId AgentId, QxId ClaimId, DateTimeOffset At, bool? Right);
