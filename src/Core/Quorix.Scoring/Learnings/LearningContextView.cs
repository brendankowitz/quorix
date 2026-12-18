// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Scoring.Learnings;

/// <summary>A learning in one context as readers see it: its status (from evidence) and its prominence (status plus votes).</summary>
public sealed record LearningContextView(LearningAssessment Assessment, double Prominence);
