// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Markets;

/// <summary>The outcome for each handled claim, plus claims that could not be handled at all and why (plain sentences).</summary>
public sealed record ResolutionBatch(IReadOnlyList<ClaimOutcome> Outcomes, IReadOnlyList<ResolutionFailure> Failures);

/// <summary>A claim the service could not handle at all, for example because its stored deadline is not a session close of its market.</summary>
public sealed record ResolutionFailure(QxId ClaimId, string Message);
