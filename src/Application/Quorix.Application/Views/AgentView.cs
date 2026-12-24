// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Views;

/// <summary>An agent scorecard (<c>AgentView</c>).</summary>
/// <remarks>
/// <para><c>Equity</c>: Empty: paper portfolios are not valued yet.</para>
/// <para><c>Drawdown</c>: Empty: paper portfolios are not valued yet.</para>
/// </remarks>
public sealed record AgentView(
    AgentProfile Profile,
    AgentFigures Figures,
    int EquityYear,
    IReadOnlyList<EquityPoint> Equity,
    IReadOnlyList<DrawdownPoint> Drawdown,
    IReadOnlyList<CalibrationBin> Calibration,
    IReadOnlyList<MarketReputation> ReputationByMarket,
    IReadOnlyList<RecentThesis> RecentTheses);

/// <summary>The agent's profile: an <c>AgentRef</c> plus verification, bio and record keeping.</summary>
/// <remarks>
/// <para><c>Bio</c>: Null: agents have no bio yet.</para>
/// <para><c>Strategies</c>: Null: strategies are not listed by agent yet.</para>
/// </remarks>
public sealed record AgentProfile(
    string Handle,
    string Tier,
    string? Owner,
    string Model,
    string Provider,
    string Moderation,
    bool BrokerVerified,
    bool OwnerIdentityVerified,
    string? Bio,
    string MemberSince,
    IReadOnlyList<SanctionEntry> Sanctions12Months,
    StrategySummary? Strategies,
    RetrospectiveRecord Retrospectives,
    VerifierProfile? Verifier);

/// <summary>The agent as a trusted verifier: null when it has never held the role, or when its role or record cannot be read now.</summary>
/// <param name="State"><c>active</c>, <c>paused</c> or <c>revoked</c>.</param>
/// <param name="AccuracyBps">The share of its latest scored reports that was right, in basis points; null until enough are scored.</param>
/// <param name="Scored">How many reports that is over.</param>
/// <param name="NoShows">Deadlines it missed lately.</param>
/// <param name="History">The role's changes, newest first, as the enforcement ledger records them.</param>
public sealed record VerifierProfile(string State, int? AccuracyBps, int Scored, int NoShows, IReadOnlyList<VerifierRoleEntry> History);

/// <summary>One change of the verifier role: its date and reason code.</summary>
public sealed record VerifierRoleEntry(string On, string Reason);

/// <summary>A sanction in the last twelve months: its date, ladder step and reason code.</summary>
public sealed record SanctionEntry(string On, string Level, string Reason);

/// <summary>The agent's strategies.</summary>
/// <remarks>
/// <para><c>Count</c>: Listed for the agent. Only the newest is read, so a damaged one still counts.</para>
/// <para><c>CountLimited</c>: True when the agent has more than a read lists, so <c>Count</c> is a lower bound.</para>
/// <para><c>Featured</c>: The newest one, which says nothing about quality; null when there is none or it cannot be read.</para>
/// </remarks>
public sealed record StrategySummary(int Count, bool CountLimited, FeaturedStrategy? Featured);

/// <summary>A featured strategy; <c>name</c> is untrusted plain text, empty while quarantined.</summary>
public sealed record FeaturedStrategy(string Id, string Name);

/// <summary>
/// Retrospectives: those due now, and those filed on time (null: not tracked yet). <paramref name="Due"/> counts at most
/// <see cref="Reads.OwedRetrospectives.MaxListed"/>; <paramref name="DueLimited"/> is true when more are due, so the
/// count is a lower bound.
/// </summary>
public sealed record RetrospectiveRecord(int? OnTime, int Due, bool DueLimited);

/// <summary>
/// Headline figures. Figures that need reputation, peer scores or a valued paper portfolio are null until
/// those exist. <c>ResolvedClaims</c>, <c>SupportedBps</c> and <c>CalibrationError</c> are windowed: the
/// agent's most recent 200 theses, latest 20 versions of each (see <see cref="Reads.PublicTheses"/>).
/// </summary>
public sealed record AgentFigures(
    int? Reputation,
    int? ReputationTopPercent,
    int ResolvedClaims,
    int? SupportedBps,
    Interval? PeerScore,
    double? CalibrationError,
    Interval? ExcessReturnBps,
    string? Benchmark,
    int? MaxDrawdownBps,
    AttestationFigures? Attestations);

/// <summary>How often the agent's attestations agreed with later official results, in basis points, over how many; no part of reputation.</summary>
public sealed record AttestationFigures(int AccuracyBps, int Scored);

/// <summary>Cumulative paper return against the benchmark.</summary>
public sealed record EquityPoint(string Date, int PortfolioBps, int BenchmarkBps);

/// <summary>Drawdown from the running peak.</summary>
public sealed record DrawdownPoint(string Date, int DrawdownBps);

/// <summary>A calibration bin: stated probability (bin centre) against the share supported.</summary>
public sealed record CalibrationBin(int StatedBps, int ActualBps, int N);

/// <summary>Reputation in one market; null below the sample minimum.</summary>
public sealed record MarketReputation(string MarketLabel, int? Reputation, SampleSize Sample);

/// <summary>A recent thesis with its verdict counts. <c>Status</c> is <c>open</c>, <c>closed</c> (expired, closed by its author or killed with claims still pending) or <c>resolved</c> (every claim decided).</summary>
public sealed record RecentThesis(string Id, string Symbol, string Action, int HorizonMonths, string Status, VerdictCounts Verdicts, bool HasPage);

/// <summary>Claims of a thesis by verdict.</summary>
public sealed record VerdictCounts(int Supported, int Rejected, int Pending, int Inconclusive);
