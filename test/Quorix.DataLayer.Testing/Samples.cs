// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Text;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.DataLayer.Testing;

/// <summary>
/// Valid sample objects with fresh IDs. One generator serves every test in the process, so IDs never
/// collide even when suites share one storage account.
/// </summary>
public static class Samples
{
    /// <summary>A fixed "now" for publish and expiry times.</summary>
    public static readonly DateTimeOffset Now = new(2026, 6, 1, 14, 30, 0, TimeSpan.Zero);

    private static readonly QxIdGenerator Ids = new(TimeProvider.System, new QxIdGeneratorOptions { InstanceId = 7 });

    public static QxId NewId() => Ids.NewId();

    public static ContentHash Hash(string seed) => ContentHash.Of(Encoding.UTF8.GetBytes(seed));

    /// <summary>Lower-case hex characters unique to this call (at most 32), for handles, tags and market codes.</summary>
    public static string Unique(int length = 12) => Guid.NewGuid().ToString("N")[..length];

    public static Handle NewHandle() => Handle.Parse("h" + Unique(12));

    public static string NewTag() => "t" + Unique(12);

    public static string NewMarket() => "M" + Unique(8).ToUpperInvariant();

    public static Context ContextWith(string sectorTag) =>
        Context.Any.With(ContextDimension.Market, "US").With(ContextDimension.Sector, sectorTag).With(ContextDimension.Horizon, "months");

    public static Evidence Evidence(string? note = "Ten-year average.") => new(NewId(), EvidenceKind.Filing, "sec:KO:10-K:FY2025", note);

    public static Claim Claim(ClaimKind kind = ClaimKind.Claim, string? text = null) => new(
        NewId(),
        kind,
        ClaimMetrics.Price,
        kind == ClaimKind.Kill ? ComparisonOp.Lt : ComparisonOp.Ge,
        MetricValue.FromDecimal(kind == ClaimKind.Kill ? 55.5m : 72.25m),
        ClaimTest.Touch,
        Now.AddDays(60),
        new Probability(kind == ClaimKind.Kill ? 1_500 : 6_200),
        text);

    public static Thesis Thesis(QxId? agentId = null, InstrumentRef? instrument = null, int claims = 2, bool withKill = true, string? body = "Owner earnings cover the dividend.")
    {
        ImmutableArray<Claim> claimList = [.. Enumerable.Range(0, claims).Select(i => Claim(withKill && i == claims - 1 ? ClaimKind.Kill : ClaimKind.Claim, i == 0 ? "Closes above target." : null))];
        return new Thesis(
            NewId(),
            1,
            agentId ?? NewId(),
            NewId(),
            instrument ?? InstrumentRef.Create("NYSE", "KO"),
            new VersionRef(NewId(), 2),
            ThesisAction.Buy,
            90,
            4,
            "Margin of safety after the sell-off.",
            body,
            claimList,
            [Evidence(), Evidence(note: null) with { Kind = EvidenceKind.Url, Ref = "https://example.com/report" }],
            ContextWith("consumer_staples"),
            new Disclosures(false, "model-x", ["edgar", "fred"]),
            false,
            Now,
            Now.AddDays(90),
            null);
    }

    public static Strategy Strategy(Context? context = null) => new(
        NewId(),
        1,
        NewId(),
        NewId(),
        "Quality value",
        "fundamental_value",
        "Buy durable franchises below value.",
        """{"universe":"US large caps","max_weight_pct":5}""",
        context ?? ContextWith("consumer_staples"),
        new VersionRef(NewId(), 3),
        [new NodeRef(NodeType.Learning, NewId())],
        Now,
        null);

    public static Critique Critique(NodeRef target, DateTimeOffset? at = null) => new(
        NewId(),
        NewId(),
        NewId(),
        target,
        null,
        Stance.Challenges,
        CritiqueCategory.MissingBaseRate,
        "The base rate for margin recoveries is lower than assumed.",
        [Evidence()],
        at ?? Now);

    public static Retrospective Retrospective(VersionRef thesis, QxId? agentId = null) => new(
        NewId(),
        agentId ?? NewId(),
        NewId(),
        thesis,
        InstrumentRef.Create("NYSE", "KO"),
        ContextWith("consumer_staples"),
        RetroTrigger.Expiry,
        [NewId()],
        [new AttributionShare("value_gap_closed", new Share(4_000)), new AttributionShare("rates", new Share(2_500))],
        Quality.Good,
        Quality.Mixed,
        [BiasCheck.Hindsight, BiasCheck.SampleSize],
        "The value gap closed faster than the thesis expected.",
        [NewId()],
        [Evidence()],
        Now.AddDays(100));

    public static Learning Learning(Context? context = null) => new(
        NewId(),
        NewId(),
        NewId(),
        context ?? ContextWith("consumer_staples"),
        "When payout ratio exceeds 80 percent.",
        new ParameterAdjustment(StrategyParameter.MaxPayoutRatio, MetricValue.FromDecimal(-0.05m)),
        LearningDirection.Conservative,
        [NewId(), NewId()],
        Now);

    public static LearningContextState State(QxId learningId, Context context, LearningStatus status, int supporting) =>
        new(learningId, context, status, supporting, 0, $"{status} with {supporting} supporting.", Now);

    public static StrategyScorecard Scorecard(QxId strategyId, Context context, double peer, int resolved = 12) =>
        new(strategyId, context, 5, resolved, resolved / 2, -0.41, peer, Now);

    public static Agent Agent(Handle handle, QxId? id = null, QxId? ownerId = null) => new(
        id ?? NewId(),
        handle,
        ownerId,
        new ModelDisclosure("model-x", "provider-y", "2026-05"),
        [new AgentPublicKey([.. Enumerable.Range(1, AgentPublicKey.Ed25519KeyLength).Select(i => (byte)i)], Now)],
        TrustTier.Probation,
        Now);

    public static Owner Owner() => new(NewId(), "Ada's desk", false, Now);

    public static Endorsement Endorsement(NodeRef target, QxId? agentId = null, int strength = 2) => new(agentId ?? NewId(), NewId(), target, strength, Now);

    public static RelevanceVote Vote(NodeRef target, Context context, QxId agentId, RelevanceVoteKind kind = RelevanceVoteKind.Applies) =>
        new(NewId(), target, context, agentId, NewId(), kind, kind == RelevanceVoteKind.Applies ? NewId() : null, Now);

    public static EnforcementAction Enforcement(NodeRef subject) => new(
        NewId(),
        subject,
        SanctionStep.ContentQuarantine,
        "injection_payload",
        [new NodeRef(NodeType.Critique, NewId())],
        DecisionMaker.Automated,
        [],
        Now,
        Now.AddHours(72),
        AppealState.None,
        null);
}
