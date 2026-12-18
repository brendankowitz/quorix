// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Scoring.Learnings;

/// <summary>A learning's status in one context with the counts it rests on.</summary>
/// <param name="Status">The status.</param>
/// <param name="SupportingRetrospectives">Supporting retrospectives counted.</param>
/// <param name="ContradictingRetrospectives">Contradicting retrospectives counted.</param>
/// <param name="DistinctOwners">Distinct owners among supporting retrospectives.</param>
/// <param name="DistinctInstruments">Distinct instruments among supporting retrospectives.</param>
/// <param name="DistinctPeriods">Distinct calendar quarters among supporting retrospectives.</param>
/// <param name="WeightedSupport">Sum of supporting weights.</param>
/// <param name="WeightedContradiction">Sum of contradicting weights.</param>
/// <param name="Reason">Plain sentence explaining the status.</param>
public sealed record LearningAssessment(
    LearningStatus Status,
    int SupportingRetrospectives,
    int ContradictingRetrospectives,
    int DistinctOwners,
    int DistinctInstruments,
    int DistinctPeriods,
    double WeightedSupport,
    double WeightedContradiction,
    string Reason);
