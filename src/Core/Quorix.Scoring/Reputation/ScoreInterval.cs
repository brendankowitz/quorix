// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Scoring.Reputation;

/// <summary>A score with the low and high ends of its 90% interval.</summary>
public sealed record ScoreInterval(double Score, double Low, double High);
