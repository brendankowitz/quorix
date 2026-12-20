// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.FinancialSkills.Importer.Journal;

/// <summary>A claim a retrospective's Claims table reviews.</summary>
/// <param name="PredictionId">The prediction it belongs to when the row names one; null for a bare claim id.</param>
/// <param name="ClaimId">The journal claim id, for example <c>c2</c> or <c>k1</c>.</param>
public sealed record ReviewedClaim(string? PredictionId, string ClaimId);
