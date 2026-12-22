// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Units;

namespace Quorix.Markets.Tests;

internal static class Fixtures
{
    private static int _sequence;

    public static readonly InstrumentRef Ko = InstrumentRef.Create("NYSE", "KO");

    public static readonly InstrumentRef Spy = InstrumentRef.Create("NYSE", "SPY");

    public static readonly InstrumentRef Eth = InstrumentRef.Create("CRYPTO", "ETH-USD");

    public static readonly InstrumentRef Btc = InstrumentRef.Create("CRYPTO", "BTC-USD");

    public static DateTimeOffset Utc(int year, int month, int day, int hour = 0, int minute = 0) =>
        new(year, month, day, hour, minute, 0, TimeSpan.Zero);

    public static Price P(decimal value) => Price.FromDecimal(value);

    public static Claim MakeClaim(string metric, ComparisonOp op, decimal target, ClaimTest test, DateTimeOffset by) =>
        new(
            QxId.Create(Utc(2026, 1, 1), 0, Interlocked.Increment(ref _sequence) & QxId.MaxSequence),
            ClaimKind.Claim,
            metric,
            op,
            MetricValue.FromDecimal(target),
            test,
            by,
            new Probability(6000),
            Text: null);

    public static Claim TextClaim(DateTimeOffset by) =>
        MakeClaim(ClaimMetrics.Price, ComparisonOp.Gt, 1, ClaimTest.At, by) with { Metric = ClaimMetrics.Text, Op = null, Target = null, Text = "The moat widens." };

    public static VersionRef Thesis() => new(QxId.Create(Utc(2026, 1, 1), 1, 1), 1);

    /// <summary>The issuer every fixture item's instrument was bound to.</summary>
    public const string Issuer = "issuer-1";

    /// <summary>When every fixture item's thesis was accepted: before any fixture's fiscal year ended.</summary>
    public static DateTimeOffset AcceptedAt { get; } = Utc(2025, 1, 2);

    public static ClaimToResolve Item(Claim claim, InstrumentRef instrument, PriceObservation? entry) =>
        new(claim, Thesis(), instrument, entry, Issuer, AcceptedAt);

    /// <summary>One close per session day from <paramref name="from"/> to <paramref name="to"/> inclusive, priced by <paramref name="price"/>.</summary>
    public static PriceObservation[] SessionCloses(IMarketCalendar calendar, DateOnly from, DateOnly to, Func<int, decimal> price)
    {
        List<PriceObservation> closes = [];
        int index = 0;
        for (DateOnly day = from; day <= to; day = day.AddDays(1))
        {
            if (calendar.IsSessionDay(day))
            {
                closes.Add(new PriceObservation(calendar.SessionClose(day), P(price(index++))));
            }
        }

        return [.. closes];
    }

    /// <summary>An enabled fundamentals source for revenue that is never read: resolvers judge from the data they are handed.</summary>
    public sealed class StubFundamentals : IFundamentalsSource
    {
        public DataSource Source { get; } = new("stub-fundamentals", "Stub", "Source: stub.");

        public bool Enabled => true;

        public bool Supports(string metric) => metric == "revenue";

        public Task<string?> IdentifyAsync(InstrumentRef instrument, DateTimeOffset notBefore, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("A resolver judges from the data it is handed.");

        public Task<FundamentalsReading?> ReadAsync(string issuer, string metric, DateOnly deadline, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("A resolver judges from the data it is handed.");
    }
}
