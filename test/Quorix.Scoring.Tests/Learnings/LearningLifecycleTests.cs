// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using CsCheck;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Scoring.Learnings;

namespace Quorix.Scoring.Tests.Learnings;

/// <summary>INV-9: per-context learning lifecycle; votes never change status.</summary>
public sealed class LearningLifecycleTests
{
    private static readonly DateTimeOffset AsOf = new(2027, 6, 30, 0, 0, 0, TimeSpan.Zero);
    private static readonly InstrumentRef[] Instruments =
        [.. new[] { "KO", "PEP", "PG", "CL", "KMB" }.Select(s => InstrumentRef.Create("NYSE", s))];

    private static int _retro;

    private static QxId Owner(int n) => QxId.Create(1, (ushort)n);

    private static RetroEvidence Support(int owner, int instrument, double weight = 1, int monthsAgo = 1) =>
        new(QxId.Create(2, (ushort)++_retro), Owner(owner), Instruments[instrument], EvidenceStance.Supports, weight, AsOf.AddMonths(-monthsAgo));

    private static RetroEvidence Contradict(int owner, int instrument, double weight = 1, int monthsAgo = 1) =>
        Support(owner, instrument, weight, monthsAgo) with { Stance = EvidenceStance.Contradicts };

    private static readonly Gen<RetroEvidence> AnyEvidence =
        Gen.Select(Gen.Int[0, 65_535], Gen.Int[0, 7], Gen.Int[0, 4], Gen.Enum<EvidenceStance>(), Gen.Double[0, 3], Gen.Int[-2, 30])
            .Select(t => new RetroEvidence(
                QxId.Create(3, (ushort)t.Item1), Owner(t.Item2), Instruments[t.Item3], t.Item4, t.Item5, AsOf.AddMonths(-t.Item6)));

    private static readonly Gen<CastVote> AnyVote =
        Gen.Select(Gen.Int[0, 20], Gen.Enum<RelevanceVoteKind>(), Gen.Bool, Gen.Enum<TrustTier>(), Gen.Double[0, 5])
            .Select(t => new CastVote(
                new RelevanceVote(QxId.Create(4, (ushort)t.Item1), new NodeRef(NodeType.Learning, Owner(99)), Context.Any,
                    Owner(t.Item1), Owner(t.Item1), t.Item2, t.Item3 ? Owner(500) : null, AsOf.AddDays(-t.Item1)),
                t.Item4, t.Item5));

    [Fact]
    public void GivenNoEvidence_WhenEvaluated_ThenTheLearningIsUntested()
    {
        LearningLifecycle.Evaluate(LearningDirection.Conservative, [], AsOf).Status.ShouldBe(LearningStatus.Untested);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void GivenOneOrTwoSupportingRetrospectives_WhenEvaluated_ThenTheLearningIsAHypothesis(int count)
    {
        RetroEvidence[] evidence = [.. Enumerable.Range(0, count).Select(i => Support(i, i))];
        LearningLifecycle.Evaluate(LearningDirection.Conservative, evidence, AsOf).Status.ShouldBe(LearningStatus.Hypothesis);
    }

    [Fact]
    public void GivenThreeOwnersOnThreeInstruments_WhenEvaluated_ThenAConservativeLearningIsAdopted()
    {
        // Act
        LearningAssessment assessment = LearningLifecycle.Evaluate(
            LearningDirection.Conservative, [Support(0, 0), Support(1, 1), Support(2, 2)], AsOf);

        // Assert
        assessment.Status.ShouldBe(LearningStatus.Adopted);
        assessment.DistinctOwners.ShouldBe(3);
    }

    [Fact]
    public void GivenThreeOwnersOnThreeInstruments_WhenThePermissiveBarApplies_ThenSixOwnersAreNeeded()
    {
        RetroEvidence[] three = [Support(0, 0), Support(1, 1), Support(2, 2)];
        RetroEvidence[] six = [.. three, Support(3, 3), Support(4, 4), Support(5, 0)];

        LearningLifecycle.Evaluate(LearningDirection.Permissive, three, AsOf).Status.ShouldBe(LearningStatus.Hypothesis);
        LearningLifecycle.Evaluate(LearningDirection.Permissive, six, AsOf).Status.ShouldBe(LearningStatus.Adopted);
    }

    [Fact]
    public void GivenManyRetrospectivesFromOneOwner_WhenEvaluated_ThenItStaysAHypothesis()
    {
        RetroEvidence[] evidence = [.. Enumerable.Range(0, 5).Select(i => Support(0, i))];
        LearningLifecycle.Evaluate(LearningDirection.Conservative, evidence, AsOf).Status.ShouldBe(LearningStatus.Hypothesis);
    }

    [Fact]
    public void GivenThreeOwnersOnOneInstrumentInOneQuarter_WhenEvaluated_ThenCoverageIsMissingAndItStaysAHypothesis()
    {
        RetroEvidence[] evidence = [Support(0, 0), Support(1, 0), Support(2, 0)];
        LearningLifecycle.Evaluate(LearningDirection.Conservative, evidence, AsOf).Status.ShouldBe(LearningStatus.Hypothesis);
    }

    [Fact]
    public void GivenThreeOwnersOnOneInstrumentAcrossThreeQuarters_WhenEvaluated_ThenPeriodsCountAsCoverage()
    {
        RetroEvidence[] evidence = [Support(0, 0, monthsAgo: 1), Support(1, 0, monthsAgo: 4), Support(2, 0, monthsAgo: 7)];
        LearningLifecycle.Evaluate(LearningDirection.Conservative, evidence, AsOf).Status.ShouldBe(LearningStatus.Adopted);
    }

    [Fact]
    public void GivenContradictionAtHalfOfSupport_WhenEvaluated_ThenTheLearningIsContested()
    {
        RetroEvidence[] evidence = [Support(0, 0), Support(1, 1), Support(2, 2), Support(3, 3), Contradict(4, 4), Contradict(5, 0)];
        LearningLifecycle.Evaluate(LearningDirection.Conservative, evidence, AsOf).Status.ShouldBe(LearningStatus.Contested);
    }

    [Fact]
    public void GivenContradictionAboveSupport_WhenEvaluated_ThenTheLearningIsRetiredNotContested()
    {
        RetroEvidence[] evidence = [Support(0, 0), Contradict(1, 1), Contradict(2, 2)];
        LearningAssessment assessment = LearningLifecycle.Evaluate(LearningDirection.Conservative, evidence, AsOf);
        assessment.Status.ShouldBe(LearningStatus.Retired);
        assessment.Reason.ShouldBe("Contradicting evidence outweighs supporting evidence in this context.");
    }

    [Fact]
    public void GivenNoSupportFor24Months_WhenEvaluated_ThenTheLearningIsRetired()
    {
        RetroEvidence[] evidence = [Support(0, 0, monthsAgo: 25), Support(1, 1, monthsAgo: 26), Support(2, 2, monthsAgo: 30)];
        LearningLifecycle.Evaluate(LearningDirection.Conservative, evidence, AsOf).Status.ShouldBe(LearningStatus.Retired);
    }

    [Fact]
    public void GivenZeroWeightOrFutureOrDuplicateEvidence_WhenEvaluated_ThenItIsIgnored()
    {
        // Arrange
        RetroEvidence supported = Support(0, 0);
        RetroEvidence[] evidence = [supported, supported, Support(1, 1, weight: 0), Support(2, 2, monthsAgo: -1)];

        // Act
        LearningAssessment assessment = LearningLifecycle.Evaluate(LearningDirection.Conservative, evidence, AsOf);

        // Assert
        assessment.SupportingRetrospectives.ShouldBe(1);
        assessment.Status.ShouldBe(LearningStatus.Hypothesis);
    }

    [Fact]
    public void GivenAnyEvidence_WhenAdopted_ThenEnoughDistinctOwnersSupportedItForItsDirection()
    {
        Gen.Select(AnyEvidence.Array[0, 30], Gen.Enum<LearningDirection>()).Sample((evidence, direction) =>
        {
            // Act
            LearningAssessment assessment = LearningLifecycle.Evaluate(direction, evidence, AsOf);

            // Assert
            if (assessment.Status == LearningStatus.Adopted)
            {
                int owners = evidence
                    .Where(e => e.Stance == EvidenceStance.Supports && e.Weight > 0 && e.At <= AsOf)
                    .Select(e => e.OwnerId).Distinct().Count();
                owners.ShouldBeGreaterThanOrEqualTo(direction == LearningDirection.Permissive ? 6 : 3);
                Math.Max(assessment.DistinctInstruments, assessment.DistinctPeriods).ShouldBeGreaterThanOrEqualTo(3);
            }
        });
    }

    [Fact]
    public void GivenAnyEvidence_WhenContradictionExceedsHalfOfSupport_ThenTheLearningIsNeverAdopted()
    {
        Gen.Select(AnyEvidence.Array[0, 30], Gen.Enum<LearningDirection>()).Sample((evidence, direction) =>
        {
            // Act
            LearningAssessment assessment = LearningLifecycle.Evaluate(direction, evidence, AsOf);

            // Assert
            if (assessment.WeightedContradiction * 2 > assessment.WeightedSupport)
            {
                assessment.Status.ShouldNotBe(LearningStatus.Adopted);
            }

            if (assessment.WeightedContradiction > assessment.WeightedSupport)
            {
                assessment.Status.ShouldBe(LearningStatus.Retired);
            }
        });
    }

    [Fact]
    public void GivenAnyEvidenceAndAnyVotes_WhenAssessed_ThenTheStatusIsTheSameAsWithoutVotes()
    {
        Gen.Select(AnyEvidence.Array[0, 20], AnyVote.Array[0, 20], Gen.Enum<LearningDirection>()).Sample((evidence, votes, direction) =>
        {
            // Act
            LearningContextView withVotes = LearningLifecycle.Assess(direction, evidence, votes, AsOf);
            LearningAssessment withoutVotes = LearningLifecycle.Evaluate(direction, evidence, AsOf);

            // Assert
            withVotes.Assessment.Status.ShouldBe(withoutVotes.Status);
            withVotes.Prominence.ShouldBeInRange(0, 1);
        });
    }
}
