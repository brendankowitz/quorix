// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using CsCheck;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;

namespace Quorix.Markets.Tests.Resolvers;

/// <summary>INV-4 (watermark, never wall-clock) and INV-5 (entry = first close strictly after acceptance), as properties.</summary>
public sealed class ResolutionInvariantTests
{
    private static readonly UsEquityResolver Resolver = new(UsEquityResolver.Nyse, new InMemoryPriceSource("fixture", PriceLicence.Full));
    private static readonly DateTimeOffset EntryAt = Fixtures.Utc(2026, 3, 9, 20);
    private static readonly DateTimeOffset Deadline = Resolver.DeadlineFor(new DateOnly(2026, 4, 10));
    private static readonly PriceObservation[] Sessions = Fixtures.SessionCloses(Resolver.Calendar, new DateOnly(2026, 3, 9), new DateOnly(2026, 4, 10), i => 100);

    [Fact]
    public void GivenAnyWatermarkBeforeTheDeadline_WhenAClaimIsResolvedAtAnyWallClock_ThenItIsNeverRejectedOrInconclusiveAndAnAtClaimIsPending()
    {
        Gen.Select(Gen.Int[0, Sessions.Length - 2], Gen.Long[1, 500], Gen.Enum<ComparisonOp>(), Gen.Enum<ClaimTest>(), Gen.Int[0, 5000], Gen.Bool)
            .Sample((lastKnown, closeTimes100, op, test, asOfDays, usePrice) =>
            {
                // Arrange: closes exist only through the watermark, which is before the deadline.
                PriceObservation[] known = [.. Sessions.Take(lastKnown + 1).Select((c, i) => c with { Close = Fixtures.P((closeTimes100 + i) / 10m) })];
                PriceSeries prices = new(known, known[^1].At);
                string metric = usePrice ? ClaimMetrics.Price : ClaimMetrics.Return;
                Claim claim = Fixtures.MakeClaim(metric, op, usePrice ? 55 : 0.2m, test, Deadline);
                ClaimToResolve item = Fixtures.Item(claim, Fixtures.Ko, new PriceObservation(EntryAt, Fixtures.P(50)));

                // Act: the wall clock may be far past the deadline; the data is not.
                ClaimResolution resolution = Resolver.Resolve(item, new ResolutionData(prices, null, null), Deadline.AddDays(asOfDays));

                // Assert
                bool undecidedByAbsence = resolution.Verdict is not (Verdict.Rejected or Verdict.Inconclusive);
                bool atWaits = test != ClaimTest.At || resolution.Verdict == Verdict.Pending;
                return undecidedByAbsence && atWaits;
            });
    }

    [Fact]
    public void GivenAnyAcceptanceInstant_WhenTheEntryIsChosenFromAFullSet_ThenItIsTheFirstCloseStrictlyAfterAcceptance()
    {
        IMarketCalendar calendar = Resolver.Calendar;
        PriceObservation[] all = Fixtures.SessionCloses(calendar, new DateOnly(2026, 1, 2), new DateOnly(2028, 12, 29), i => 10 + (i % 90));
        Gen.Long[Fixtures.Utc(2026, 1, 6).ToUnixTimeMilliseconds(), Fixtures.Utc(2028, 12, 20).ToUnixTimeMilliseconds()]
            .Select(DateTimeOffset.FromUnixTimeMilliseconds)
            .Sample(acceptedAt =>
            {
                // Act
                PriceObservation? entry = MarketResolver.FirstCloseAfter(acceptedAt, all);

                // Assert: strictly after, equal to the calendar's next close, and no close between.
                return entry is { } e
                    && e.At > acceptedAt
                    && e.At == Resolver.EntryMarkAfter(acceptedAt)
                    && !all.Any(c => c.At > acceptedAt && c.At < e.At);
            });
    }

    [Fact]
    public void GivenAnyClaimByInstant_WhenTheDeadlineIsMapped_ThenItIsASessionCloseOnOrBeforeTheDateAndMappingIsIdempotent()
    {
        Gen.Long[Fixtures.Utc(2026, 1, 6).ToUnixTimeMilliseconds(), Fixtures.Utc(2028, 12, 20).ToUnixTimeMilliseconds()]
            .Select(DateTimeOffset.FromUnixTimeMilliseconds)
            .Sample(by =>
            {
                Claim claim = Fixtures.MakeClaim(ClaimMetrics.Price, ComparisonOp.Gt, 1, ClaimTest.At, by);
                DateTimeOffset deadline = Resolver.DeadlineOf(claim);
                Claim mapped = claim with { By = deadline };
                DateOnly localDay = Resolver.Calendar.LocalDate(by);
                return Resolver.Calendar.LocalDate(deadline) <= localDay
                    && Resolver.Calendar.IsSessionDay(Resolver.Calendar.LocalDate(deadline))
                    && Resolver.DeadlineOf(mapped) == deadline;
            });
    }
}
