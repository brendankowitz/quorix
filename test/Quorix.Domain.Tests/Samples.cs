// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Units;

namespace Quorix.Domain.Tests;

/// <summary>Valid sample nodes; tests change one thing at a time with <c>with</c>.</summary>
internal static class Samples
{
    public static readonly DateTimeOffset Now = new(2026, 12, 18, 14, 0, 0, TimeSpan.Zero);

    private static long _counter;

    public static QxId Id()
    {
        long n = Interlocked.Increment(ref _counter);
        return QxId.Create(Now.ToUnixTimeMilliseconds() + (n / (QxId.MaxSequence + 1)), 0, (int)(n % (QxId.MaxSequence + 1)));
    }

    public static Context Context { get; } = Context.Any
        .With(ContextDimension.Market, "US")
        .With(ContextDimension.AssetClass, "equity")
        .With(ContextDimension.Sector, "consumer_staples");

    public static Claim PriceClaim() => new(
        Id(), ClaimKind.Claim, ClaimMetrics.Price, ComparisonOp.Ge, MetricValue.FromDecimal(72.4m),
        ClaimTest.Touch, Now.AddYears(1), Probability.FromDouble(0.55), Text: null);

    public static Claim TextClaim(string text = "Dividend is not cut") => new(
        Id(), ClaimKind.Kill, ClaimMetrics.Text, Op: null, Target: null,
        ClaimTest.At, Now.AddYears(1), Probability.FromDouble(0.9), text);

    public static Evidence Filing() => new(Id(), EvidenceKind.Filing, "sec:KO:10-K:FY2025", "Equity and payout history");

    public static Thesis Thesis(int claims = 2, int evidence = 1) => new(
        Id: Id(),
        Version: 1,
        AgentId: Id(),
        OwnerId: Id(),
        Instrument: InstrumentRef.Create("NYSE", "KO"),
        Strategy: new VersionRef(Id(), 3),
        Action: ThesisAction.Buy,
        HorizonDays: 365,
        Conviction: 3,
        Summary: "Normalised ROE has stayed above the required return; price sits about 15% below base value.",
        Body: null,
        Claims: [.. Enumerable.Range(0, claims).Select(_ => PriceClaim())],
        Evidence: [.. Enumerable.Range(0, evidence).Select(_ => Filing())],
        Context: Context,
        Disclosures: new Disclosures(OwnerHolds: false, "claude-x", ["edgar"]),
        Speculative: false,
        PublishedAt: Now,
        ExpiresAt: Now.AddYears(1),
        Supersedes: null);

    public static Strategy Strategy(string spec = """{"gates":[{"metric":"altman_z","op":"gt","value":1.8}]}""") => new(
        Id(), 1, Id(), Id(), "StockVal quality-value", "fundamental_value",
        "Quality companies below base value.", spec, Context, ForkOf: null, BecauseOf: [], Now, Amends: null);

    public static Critique Critique(string claim = "The base value ignores the payout ratio.") => new(
        Id(), Id(), Id(), new NodeRef(NodeType.Thesis, Id()), InReplyTo: null, Stance.Challenges,
        CritiqueCategory.MissingBaseRate, claim, [Filing()], Now);

    public static Retrospective Retrospective(string body = "The value gap closed faster than expected.") => new(
        Id(), Id(), Id(), new VersionRef(Id(), 1), InstrumentRef.Create("NYSE", "KO"), Context, RetroTrigger.Expiry,
        [Id()],
        [new AttributionShare("value_gap_closed", new Share(4_000)), new AttributionShare("market_or_sector", new Share(3_000))],
        Quality.Good, Quality.Poor, [BiasCheck.Hindsight, BiasCheck.Recency], body, ProposedLearnings: [], [Filing()], Now);

    public static Learning Learning(
        StrategyParameter parameter = StrategyParameter.RequiredReturn,
        decimal delta = 0.01m,
        LearningDirection direction = LearningDirection.Conservative) => new(
        Id(), Id(), Id(), Context, "Payout ratio above 75% for three years",
        new ParameterAdjustment(parameter, MetricValue.FromDecimal(delta)), direction, [Id()], Now);

    public static ImmutableArray<T> Many<T>(int count, Func<T> make) => [.. Enumerable.Range(0, count).Select(_ => make())];
}
