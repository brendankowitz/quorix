// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Scoring.Claims;

/// <summary>The scores of one resolved claim.</summary>
/// <param name="Log">Log score, at most 0; higher is better.</param>
/// <param name="Brier">Brier score in [0, 1]; lower is better.</param>
/// <param name="Weight">1, or at most 0.1 for a trivial claim (probability above 0.95 or below 0.05).</param>
public sealed record ClaimScore(double Log, double Brier, double Weight);
