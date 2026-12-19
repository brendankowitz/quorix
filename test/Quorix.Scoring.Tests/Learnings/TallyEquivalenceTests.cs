// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using CsCheck;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;
using Quorix.Scoring.Claims;
using Quorix.Scoring.Learnings;

namespace Quorix.Scoring.Tests.Learnings;

/// <summary>The maintained aggregates decide exactly what the full evidence decides.</summary>
public sealed class TallyEquivalenceTests
{
    private static readonly DateTimeOffset AsOf = new(2027, 6, 30, 0, 0, 0, TimeSpan.Zero);
    private static readonly InstrumentRef[] Instruments =
        [.. new[] { "KO", "PEP", "PG", "CL", "KMB" }.Select(s => InstrumentRef.Create("NYSE", s))];

    // Weight-one evidence dated in the past, as the evidence store counts it: from up to eight owners.
    private static readonly Gen<RetroEvidence[]> Evidence =
        Gen.Select(Gen.Int[0, 7], Gen.Int[0, 4], Gen.Int[0, 9], Gen.Int[0, 30])
            .Array[0, 24]
            .Select(items => items.Select((t, i) => new RetroEvidence(
                TestIds.Of(3, i),
                TestIds.Of(1, t.Item1),
                Instruments[t.Item2],
                t.Item3 < 8 ? EvidenceStance.Supports : EvidenceStance.Contradicts,
                1,
                AsOf.AddMonths(-t.Item4).AddDays(-t.Item3))).ToArray());

    [Fact]
    public void GivenAnyEvidence_WhenEvaluatedFromItsTally_ThenTheAssessmentIsTheFullEvaluations()
    {
        Gen.Select(Evidence, Gen.Enum<LearningDirection>()).Sample((evidence, direction) =>
        {
            // Arrange
            LearningEvidenceTally tally = LearningEvidenceTally.Of(evidence.Select(e => new EvidenceDecision(
                TestIds.Of(9, 1),
                "CTX",
                e.RetrospectiveId,
                e.Stance == EvidenceStance.Supports ? EdgeType.DerivedFrom : EdgeType.ContradictedBy,
                e.OwnerId,
                e.Instrument,
                e.Period,
                e.At,
                Counted: true,
                Generation: 0)));

            // Act
            LearningAssessment fromTally = LearningLifecycle.Evaluate(direction, tally, AsOf);
            LearningAssessment full = LearningLifecycle.Evaluate(direction, evidence, AsOf);

            // Assert
            return fromTally == full;
        });
    }

    [Fact]
    public void GivenEvidenceAroundLeapDaysAndDatedAfterTheClock_WhenEvaluatedFromItsTallyAsOfThen_ThenTheAssessmentIsTheFullEvaluationOfWhatIsDueByThen()
    {
        // Evidence dated on and around 29 February, some of it after the clock (as writer clock skew can leave it), read
        // at clocks around the 24-month lapse of a leap-day support.
        DateTimeOffset leap = new(2028, 2, 29, 12, 0, 0, TimeSpan.Zero);
        Gen<RetroEvidence[]> evidence = Gen.Select(Gen.Int[0, 7], Gen.Int[0, 4], Gen.Int[0, 9], Gen.Int[-1, 0])
            .Array[0, 24]
            .Select(items => items.Select((t, i) => new RetroEvidence(
                TestIds.Of(3, i),
                TestIds.Of(1, t.Item1),
                Instruments[t.Item2],
                t.Item3 < 7 ? EvidenceStance.Supports : EvidenceStance.Contradicts,
                1,
                leap.AddDays(t.Item4).AddHours(t.Item3))).ToArray());
        DateTimeOffset[] clocks = [leap.AddDays(-1), leap, leap.AddDays(1), leap.AddMonths(24).AddHours(-1), leap.AddMonths(24), leap.AddMonths(24).AddHours(3), leap.AddMonths(24).AddDays(1), leap.AddMonths(24).AddDays(2)];
        Gen.Select(evidence, Gen.Enum<LearningDirection>(), Gen.Int[0, clocks.Length - 1]).Sample((items, direction, clock) =>
        {
            // Arrange
            DateTimeOffset asOf = clocks[clock];
            LearningEvidenceTally tally = LearningEvidenceTally.Of(
                items.Select(e => new EvidenceDecision(
                    TestIds.Of(9, 1),
                    "CTX",
                    e.RetrospectiveId,
                    e.Stance == EvidenceStance.Supports ? EdgeType.DerivedFrom : EdgeType.ContradictedBy,
                    e.OwnerId,
                    e.Instrument,
                    e.Period,
                    e.At,
                    Counted: true,
                    Generation: 0)),
                asOf);

            // Act
            LearningAssessment fromTally = LearningLifecycle.Evaluate(direction, tally, asOf);
            LearningAssessment full = LearningLifecycle.Evaluate(direction, [.. items.Where(e => e.At <= asOf)], asOf);

            // Assert
            return fromTally == full;
        });
    }

    [Fact]
    public void GivenAnyResolutions_WhenTheCalibrationErrorIsComputedFromTheirTally_ThenItIsTheFullComputations()
    {
        Gen.Select(Gen.Int[0, Probability.MaxBasisPoints], Gen.Bool).Array[0, 60].Sample(resolutions =>
        {
            // Arrange
            ResolutionTally tally = ResolutionTally.Of(resolutions.Select(r => ClaimContribution.Full(r.Item2 ? Verdict.Supported : Verdict.Rejected, new Probability(r.Item1))));

            // Act
            double fromTally = Calibration.Error(tally);
            double full = Calibration.Error(resolutions.Select(r => (new Probability(r.Item1), r.Item2)));

            // Assert
            return Math.Abs(fromTally - full) < 1e-9;
        });
    }

    [Fact]
    public void GivenAnySequenceOfContributionsAndOverrides_WhenEachReplacesTheClaimsLast_ThenTheTallyEqualsASinglePassOverTheFinalOnes()
    {
        Gen.Select(Gen.Int[0, 5], Gen.Int[1, 3], Gen.Int[0, Probability.MaxBasisPoints], Gen.Int[0, ClaimContribution.FullWeight]).Array[0, 40].Sample(steps =>
        {
            // Arrange: each step sets one of six claims' contribution, as a store applies it (take back, then add).
            Dictionary<int, ClaimContribution> final = [];
            ResolutionTally tally = ResolutionTally.Empty;

            // Act
            foreach ((int claim, int verdict, int bps, int weight) in steps)
            {
                ClaimContribution contribution = new((Verdict)verdict, new Probability(bps), weight);
                if (final.TryGetValue(claim, out ClaimContribution? old))
                {
                    tally = tally.Remove(old);
                }

                tally = tally.Add(contribution);
                final[claim] = contribution;
            }

            // Assert
            return tally.Equals(ResolutionTally.Of(final.Values));
        });
    }
}
