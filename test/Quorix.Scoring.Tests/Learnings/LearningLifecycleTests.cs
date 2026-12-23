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

    private static QxId Owner(int n) => TestIds.Of(1, n);

    private static RetroEvidence Support(int owner, int instrument, double weight = 1, int monthsAgo = 1) =>
        new(TestIds.Of(2, Interlocked.Increment(ref _retro)), Owner(owner), Instruments[instrument], EvidenceStance.Supports, weight, AsOf.AddMonths(-monthsAgo));

    private static RetroEvidence Contradict(int owner, int instrument, double weight = 1, int monthsAgo = 1) =>
        Support(owner, instrument, weight, monthsAgo) with { Stance = EvidenceStance.Contradicts };

    /// <summary>Evidence arrays with unique retrospective IDs, built from per-item parts.</summary>
    private static Gen<RetroEvidence[]> EvidenceArrays(Gen<EvidenceStance> stance, Gen<double> weight, Gen<int> monthsAgo, int maxCount) =>
        Gen.Select(Gen.Int[0, 7], Gen.Int[0, 4], stance, weight, monthsAgo)
            .Array[0, maxCount]
            .Select(items => items.Select((t, i) => new RetroEvidence(
                TestIds.Of(3, i), Owner(t.Item1), Instruments[t.Item2], t.Item3, t.Item4, AsOf.AddMonths(-t.Item5))).ToArray());

    /// <summary>Anything: random stances, weights (including zero) and dates (including future and stale).</summary>
    private static readonly Gen<RetroEvidence[]> AnyEvidence =
        EvidenceArrays(Gen.Enum<EvidenceStance>(), Gen.Double[0, 3], Gen.Int[-2, 30], 30);

    /// <summary>Mostly recent, supporting evidence from up to eight owners, so adoption is common.</summary>
    private static readonly Gen<RetroEvidence[]> MostlySupporting =
        EvidenceArrays(
            Gen.Int[0, 9].Select(n => n < 9 ? EvidenceStance.Supports : EvidenceStance.Contradicts),
            Gen.Double[0.5, 2],
            Gen.Int[0, 12],
            20);

    private static readonly Gen<RetroEvidence[]> Evidence = Gen.OneOf(AnyEvidence, MostlySupporting);

    /// <summary>One or two recent supporting retrospectives, with at most one contradiction of less than half their weight.</summary>
    private static readonly Gen<RetroEvidence[]> LittleSupport =
        Gen.Select(
            EvidenceArrays(Gen.Const(EvidenceStance.Supports), Gen.Double[1, 2], Gen.Int[0, 3], 2).Where(e => e.Length > 0),
            EvidenceArrays(Gen.Const(EvidenceStance.Contradicts), Gen.Double[0, 0.2], Gen.Int[0, 12], 1),
            (supporting, contradicting) => (RetroEvidence[])[.. supporting, .. contradicting.Select(e => e with { RetrospectiveId = TestIds.Of(3, 9) })]);

    private static readonly Gen<CastVote> AnyVote =
        Gen.Select(Gen.Int[0, 20], Gen.Enum<RelevanceVoteKind>(), Gen.Bool, Gen.Enum<TrustTier>(), Gen.Double[0, 5])
            .Select(t => new CastVote(
                new RelevanceVote(TestIds.Of(4, t.Item1), new NodeRef(NodeType.Learning, Owner(99)), Context.Any,
                    Owner(t.Item1), Owner(t.Item1), t.Item2, t.Item3 ? Owner(500) : null, AsOf.AddDays(-t.Item1)),
                t.Item4, t.Item5));

    private static bool HasRecentSupport(IEnumerable<RetroEvidence> evidence) =>
        evidence.Any(e => e.Stance == EvidenceStance.Supports && e.Weight > 0 && e.At <= AsOf && !LearningLifecycle.HasLapsed(e.At, AsOf));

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
    public void GivenSupportExactlyTwiceContradiction_WhenEvaluated_ThenTheTieIsContested()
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
    public void GivenZeroWeightOrFutureOrIdenticalDuplicateEvidence_WhenEvaluated_ThenItIsIgnored()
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
    public void GivenOneRetrospectiveBothSupportingAndContradicting_WhenEvaluated_ThenItIsRejectedRegardlessOfOrder()
    {
        // Arrange
        RetroEvidence supporting = Support(0, 0);
        RetroEvidence contradicting = supporting with { Stance = EvidenceStance.Contradicts };

        // Act / Assert
        Should.Throw<ArgumentException>(() => LearningLifecycle.Evaluate(LearningDirection.Conservative, [supporting, contradicting], AsOf));
        Should.Throw<ArgumentException>(() => LearningLifecycle.Evaluate(LearningDirection.Conservative, [contradicting, supporting], AsOf));
    }

    [Fact]
    public void GivenAnyEvidence_WhenAdopted_ThenEnoughDistinctOwnersAndCoverageSupportedItForItsDirection()
    {
        int adopted = 0;
        Gen.Select(Evidence, Gen.Enum<LearningDirection>()).Sample((evidence, direction) =>
        {
            // Act
            LearningAssessment assessment = LearningLifecycle.Evaluate(direction, evidence, AsOf);

            // Assert
            if (assessment.Status == LearningStatus.Adopted)
            {
                Interlocked.Increment(ref adopted);
                int owners = evidence
                    .Where(e => e.Stance == EvidenceStance.Supports && e.Weight > 0 && e.At <= AsOf)
                    .Select(e => e.OwnerId).Distinct().Count();
                owners.ShouldBeGreaterThanOrEqualTo(direction == LearningDirection.Permissive ? 6 : 3);
                Math.Max(assessment.DistinctInstruments, assessment.DistinctPeriods).ShouldBeGreaterThanOrEqualTo(3);
                assessment.WeightedSupport.ShouldBeGreaterThanOrEqualTo(2 * assessment.WeightedContradiction);
            }
        });

        adopted.ShouldBeGreaterThan(0, "the generator must produce adopted learnings for this property to mean anything");
    }

    [Fact]
    public void GivenAnyEvidence_WhenContradictionExceedsHalfOfSupport_ThenTheLearningIsNeverAdopted()
    {
        Gen.Select(Evidence, Gen.Enum<LearningDirection>()).Sample((evidence, direction) =>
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
    public void GivenContradictionAtLeastHalfOfButNotAboveSupportWithRecentSupport_WhenEvaluated_ThenTheLearningIsContested()
    {
        int contested = 0;
        Gen.Select(Evidence, Gen.Enum<LearningDirection>()).Sample((evidence, direction) =>
        {
            // Act
            LearningAssessment a = LearningLifecycle.Evaluate(direction, evidence, AsOf);

            // Assert
            double s = a.WeightedSupport;
            double c = a.WeightedContradiction;
            if (c > 0 && c * 2 >= s && c <= s && HasRecentSupport(evidence))
            {
                Interlocked.Increment(ref contested);
                a.Status.ShouldBe(LearningStatus.Contested);
            }
        });

        contested.ShouldBeGreaterThan(0);
    }

    [Fact]
    public void GivenOneOrTwoRecentSupportingRetrospectivesAndNoSeriousContradiction_WhenEvaluated_ThenTheLearningIsAHypothesis()
    {
        // Every one of these meets the condition, so the test never depends on the samples it happens to draw.
        Gen.Select(LittleSupport, Gen.Enum<LearningDirection>()).Sample((evidence, direction) =>
        {
            LearningAssessment a = LearningLifecycle.Evaluate(direction, evidence, AsOf);
            MeetsTheCondition(a, evidence).ShouldBeTrue();
            a.Status.ShouldBe(LearningStatus.Hypothesis);
        });

        // Anything else that meets it, such as stale support beside the recent one.
        Gen.Select(Evidence, Gen.Enum<LearningDirection>()).Sample((evidence, direction) =>
        {
            LearningAssessment a = LearningLifecycle.Evaluate(direction, evidence, AsOf);
            if (MeetsTheCondition(a, evidence))
            {
                a.Status.ShouldBe(LearningStatus.Hypothesis);
            }
        });

        static bool MeetsTheCondition(LearningAssessment a, RetroEvidence[] evidence) =>
            a.SupportingRetrospectives is 1 or 2 && a.WeightedContradiction * 2 < a.WeightedSupport && HasRecentSupport(evidence);
    }

    [Fact]
    public void GivenAnyEvidenceAndAnyVotes_WhenAssessed_ThenTheStatusIsTheSameAsWithoutVotes()
    {
        Gen.Select(Evidence, AnyVote.Array[0, 20], Gen.Enum<LearningDirection>()).Sample((evidence, votes, direction) =>
        {
            // Act
            LearningContextView withVotes = LearningLifecycle.Assess(direction, evidence, votes, AsOf);
            LearningAssessment withoutVotes = LearningLifecycle.Evaluate(direction, evidence, AsOf);

            // Assert
            withVotes.Assessment.Status.ShouldBe(withoutVotes.Status);
            withVotes.Prominence.ShouldBeInRange(0, 1);
        });
    }

    [Fact]
    public void GivenAnyEvidence_WhenTheAdoptionStartIsFound_ThenTheLearningIsAdoptedFromItToAsOfAndNotJustBefore()
    {
        int adopted = 0;
        Gen.Select(Evidence, Gen.Enum<LearningDirection>()).Sample((evidence, direction) =>
        {
            // Act
            DateTimeOffset? since = LearningLifecycle.AdoptedSince(direction, evidence, AsOf);

            // Assert
            bool adoptedNow = LearningLifecycle.Evaluate(direction, evidence, AsOf).Status == LearningStatus.Adopted;
            since.HasValue.ShouldBe(adoptedNow);
            if (since is not { } start)
            {
                return;
            }

            Interlocked.Increment(ref adopted);
            start.ShouldBeLessThanOrEqualTo(AsOf);
            LearningLifecycle.Evaluate(direction, evidence, start.AddTicks(-1)).Status.ShouldNotBe(LearningStatus.Adopted);
            for (DateTimeOffset t = start; t <= AsOf; t = t.AddHours(12))
            {
                LearningLifecycle.Evaluate(direction, evidence, t).Status.ShouldBe(LearningStatus.Adopted);
            }
        });

        adopted.ShouldBeGreaterThan(0);
    }

    [Fact]
    public void GivenSupportThatLapsedBeforeNewSupportArrived_WhenTheAdoptionStartIsFound_ThenItIsTheFirstNewRetrospective()
    {
        // Arrange: three owners 30 months ago (lapsed: retired), then one owner's support a month ago.
        RetroEvidence[] evidence =
        [
            Support(1, 0, monthsAgo: 30),
            Support(2, 1, monthsAgo: 30),
            Support(3, 2, monthsAgo: 30),
            Support(4, 3, monthsAgo: 1),
        ];

        // Act
        DateTimeOffset? since = LearningLifecycle.AdoptedSince(LearningDirection.Conservative, evidence, AsOf);

        // Assert
        since.ShouldBe(AsOf.AddMonths(-1));
    }

    [Fact]
    public void GivenSupportFiledOnALeapDay_WhenTheAdoptionStartIsFound_ThenTheSupportLapsesOnTheClampedDateAndNewSupportStartsANewRun()
    {
        // Arrange: support on 29 February 2024 lapses on 28 February 2026 (24 calendar months on, clamped);
        // new support arrives that morning, after the lapse.
        DateTimeOffset leapDay = new(2024, 2, 29, 0, 0, 0, TimeSpan.Zero);
        DateTimeOffset lapse = new(2026, 2, 28, 0, 0, 0, TimeSpan.Zero);
        DateTimeOffset renewed = lapse.AddHours(6);
        RetroEvidence[] old = [Support(1, 0) with { At = leapDay }, Support(2, 1) with { At = leapDay }, Support(3, 2) with { At = leapDay }];
        RetroEvidence[] evidence = [.. old, Support(4, 3) with { At = renewed }];

        // Act
        DateTimeOffset? since = LearningLifecycle.AdoptedSince(LearningDirection.Conservative, evidence, new DateTimeOffset(2026, 6, 30, 0, 0, 0, TimeSpan.Zero));

        // Assert
        LearningLifecycle.SupportLapsesAt(leapDay).ShouldBe(lapse);
        LearningLifecycle.Evaluate(LearningDirection.Conservative, old, lapse.AddTicks(-1)).Status.ShouldBe(LearningStatus.Adopted);
        LearningLifecycle.Evaluate(LearningDirection.Conservative, old, lapse).Status.ShouldBe(LearningStatus.Retired);
        since.ShouldBe(renewed);
    }

    [Fact]
    public void GivenLeapDaySupportFiledAtNoon_WhenTheAdoptionStartIsFound_ThenTheSupportLapsesAtNoonOnTheClampedDate()
    {
        // Arrange: support at noon on 29 February 2024 lapses at noon on 28 February 2026; new support arrives
        // at 18:00 that day, so the learning was retired for six hours in between.
        DateTimeOffset leapNoon = new(2024, 2, 29, 12, 0, 0, TimeSpan.Zero);
        DateTimeOffset lapse = new(2026, 2, 28, 12, 0, 0, TimeSpan.Zero);
        DateTimeOffset renewed = lapse.AddHours(6);
        RetroEvidence[] old = [Support(1, 0) with { At = leapNoon }, Support(2, 1) with { At = leapNoon }, Support(3, 2) with { At = leapNoon }];
        RetroEvidence[] evidence = [.. old, Support(4, 3) with { At = renewed }];

        // Act
        DateTimeOffset? since = LearningLifecycle.AdoptedSince(LearningDirection.Conservative, evidence, new DateTimeOffset(2026, 6, 30, 0, 0, 0, TimeSpan.Zero));

        // Assert
        LearningLifecycle.Evaluate(LearningDirection.Conservative, old, lapse.AddTicks(-1)).Status.ShouldBe(LearningStatus.Adopted);
        LearningLifecycle.Evaluate(LearningDirection.Conservative, old, lapse).Status.ShouldBe(LearningStatus.Retired);
        since.ShouldBe(renewed);
    }

    [Fact]
    public void GivenSupportThatLapsedTheDayBeforeALeapDay_WhenReadOnTheLeapDay_ThenItStaysLapsedAndTheAdoptionIsTheNewRun()
    {
        // Arrange: support at noon on 28 February 2026 lapses at noon on 28 February 2028. Subtracting 24 months
        // from 29 February 2028 06:00 gives 28 February 2026 06:00, before the support, which would revive it.
        DateTimeOffset filed = new(2026, 2, 28, 12, 0, 0, TimeSpan.Zero);
        DateTimeOffset leapMorning = new(2028, 2, 29, 6, 0, 0, TimeSpan.Zero);
        DateTimeOffset renewed = new(2028, 2, 29, 3, 0, 0, TimeSpan.Zero);
        RetroEvidence[] old = [Support(1, 0) with { At = filed }, Support(2, 1) with { At = filed }, Support(3, 2) with { At = filed }];
        RetroEvidence[] evidence = [.. old, Support(4, 3) with { At = renewed }];

        // Act
        LearningStatus onTheLeapDay = LearningLifecycle.Evaluate(LearningDirection.Conservative, old, leapMorning).Status;
        DateTimeOffset? since = LearningLifecycle.AdoptedSince(LearningDirection.Conservative, evidence, leapMorning);

        // Assert
        LearningLifecycle.Evaluate(LearningDirection.Conservative, old, new DateTimeOffset(2028, 2, 28, 13, 0, 0, TimeSpan.Zero)).Status.ShouldBe(LearningStatus.Retired);
        onTheLeapDay.ShouldBe(LearningStatus.Retired, "lapsed support never counts again");
        since.ShouldBe(renewed);
    }

    [Fact]
    public void GivenAnySupportTimeAndTwoReadTimes_WhenItHasLapsedAtTheEarlier_ThenItHasLapsedAtTheLaterAndTheStatusAgrees()
    {
        // Read times anywhere from 2023 to 2031, or within two days of a 29 February; support anywhere, or
        // within two days of 24 months before such a read, where month clamping makes 28 February and
        // 29 February less 24 months the same date. The later read is up to two days after the earlier one.
        long from = new DateTimeOffset(2023, 1, 1, 0, 0, 0, TimeSpan.Zero).UtcTicks;
        long to = new DateTimeOffset(2031, 1, 1, 0, 0, 0, TimeSpan.Zero).UtcTicks;
        Gen<DateTimeOffset> anyTime = Gen.Long[from, to].Select(t => new DateTimeOffset(t, TimeSpan.Zero));
        Gen<DateTimeOffset> nearLeapDay = Gen.Select(Gen.Bool.Select(b => b ? 2024 : 2028), Gen.Long[-2 * TimeSpan.TicksPerDay, 2 * TimeSpan.TicksPerDay])
            .Select((year, offset) => new DateTimeOffset(year, 2, 29, 0, 0, 0, TimeSpan.Zero).AddTicks(offset));
        Gen<DateTimeOffset> support = Gen.Frequency((1, anyTime), (3, nearLeapDay.Select(t => t.AddMonths(-LearningLifecycle.SupportLapseMonths))));
        Gen<DateTimeOffset> read = Gen.Frequency((1, anyTime), (3, nearLeapDay));
        Gen<(DateTimeOffset, DateTimeOffset, DateTimeOffset)> cases = Gen.Select(support, read, Gen.Long[0, 2 * TimeSpan.TicksPerDay])
            .Select((at, earlier, step) => (at, earlier, earlier.AddTicks(step)));

        cases.Sample((at, earlier, later) =>
        {
            RetroEvidence[] alone = [Support(1, 0) with { At = at }];

            if (LearningLifecycle.HasLapsed(at, earlier))
            {
                LearningLifecycle.HasLapsed(at, later).ShouldBeTrue($"support at {at:o} lapsed at {earlier:o} but not at {later:o}");
            }

            if (at <= earlier)
            {
                (LearningLifecycle.Evaluate(LearningDirection.Conservative, alone, earlier).Status == LearningStatus.Retired)
                    .ShouldBe(LearningLifecycle.HasLapsed(at, earlier));
            }
        }, iter: 20_000);
    }
}
