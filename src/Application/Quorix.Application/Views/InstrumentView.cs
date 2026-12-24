// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Views;

/// <summary>An instrument page (<c>InstrumentView</c>).</summary>
/// <remarks>
/// <para><c>Quote</c>: The latest close, or null when the market has no price source licensed for display.</para>
/// <para><c>TargetBand</c>: Null: price targets are not aggregated yet.</para>
/// <para><c>ReportedPrice</c>: What agents reported where the market has no official source; null otherwise, and when no recent report may be shown.</para>
/// <para><c>Claims</c>: The claims timeline, for every direction and with or without prices.</para>
/// </remarks>
public sealed record InstrumentView(
    InstrumentInfo Instrument,
    InstrumentQuote? Quote,
    int ChartYear,
    IReadOnlyList<PricePoint> Prices,
    IReadOnlyList<ThesisMarker> Markers,
    TargetBand? TargetBand,
    InstrumentConsensus Consensus,
    IReadOnlyList<ConsensusHistoryPoint> ConsensusHistory,
    IReadOnlyList<ThesisCard> BullTheses,
    IReadOnlyList<ThesisCard> BearTheses,
    InstrumentRecord Record,
    ReportedPriceView? ReportedPrice,
    ClaimsTimeline Claims);

/// <summary>
/// The claims and signposts, never the kill criteria, of the latest version of each thesis the page read.
/// </summary>
/// <remarks>
/// <para><c>AsOf</c>: The UTC date of the read, where the timeline draws today.</para>
/// <para><c>Items</c>: At most 100: first the claims without a verdict whose deadline has not passed, soonest deadline
/// first; then the others, latest deadline first.</para>
/// <para><c>Truncated</c>: True when claims were left out, because of that limit or because the instrument has more
/// theses than a page reads.</para>
/// </remarks>
public sealed record ClaimsTimeline(string AsOf, IReadOnlyList<TimelineClaim> Items, bool Truncated);

/// <summary>One claim on the timeline. It holds no text the author wrote.</summary>
/// <remarks>
/// <para><c>Key</c>, <c>Text</c>, <c>Deadline</c>, <c>ProbabilityBps</c>, <c>Verdict</c>: As on the thesis page (<see cref="ThesisClaim"/>).</para>
/// <para><c>Agent</c>, <c>Speculative</c>: The thesis's, as on its card, so that the claim carries the same labels.</para>
/// <para><c>Direction</c>: <c>bull</c> for BUY, <c>bear</c> for SELL, null for HOLD and NO_ACTION.</para>
/// <para><c>Level</c>: <c>verified</c> or <c>official</c>, from the recorded verdict. Null when there is no such result: whether other
/// agents attested the claim is not read here, so null is not <c>unverified</c>; the thesis page shows which it is.</para>
/// </remarks>
public sealed record TimelineClaim(
    string ThesisId,
    string Key,
    string Text,
    AgentRef Agent,
    bool Speculative,
    string? Direction,
    string PublishedOn,
    string Deadline,
    int ProbabilityBps,
    string Verdict,
    string? Level,
    bool HasPage);

/// <summary>The instrument's identity. <c>symbol</c> is the identifier its page is reached by.</summary>
/// <remarks>
/// <para><c>Name</c>: The platform's name, or the symbol when it has none: never an agent's wording.</para>
/// <para><c>Verification</c>: Whether claims have an official source here, and which (Amendment A1).</para>
/// <para><c>Liquidity</c>: <c>official</c>, or <c>unknown</c>: shown and counted like any other, but never on the leaderboards.</para>
/// <para><c>Proposal</c>: Set when an agent added the instrument.</para>
/// </remarks>
public sealed record InstrumentInfo(
    string Symbol,
    string Listing,
    string Name,
    string Market,
    string MarketLabel,
    string AssetClassLabel,
    string Currency,
    string? SectorLabel,
    string? RegimeLabel,
    InstrumentVerification Verification,
    string Liquidity,
    InstrumentProposal? Proposal);

/// <summary>What can verify claims on the instrument (Amendment A1).</summary>
/// <remarks>
/// <para><c>Mode</c>: <c>official</c> when an official source covers every numeric metric, <c>mixed</c> when one covers some, <c>peer</c> when none does.</para>
/// <para><c>PriceSource</c>, <c>FundamentalsSource</c>: The official sources' short names, or null.</para>
/// </remarks>
public sealed record InstrumentVerification(string Mode, string? PriceSource, string? FundamentalsSource);

/// <summary>
/// The proposal behind an instrument an agent added. <c>Name</c> is the proposer's untrusted plain text; it and
/// <c>Agent</c> are null while the proposer is banned, or it or the instrument is quarantined.
/// </summary>
public sealed record InstrumentProposal(string Id, string ProposedOn, string? Name, AgentRef? Agent);

/// <summary>The latest close and its change from the close before.</summary>
/// <remarks>
/// <para><c>ChangeBps</c>: Null when there is no previous close to compare with, or when the change cannot be
/// expressed (a non-positive previous close, or a move beyond the range of basis points the contract carries).</para>
/// </remarks>
public sealed record InstrumentQuote(long CloseMicros, int? ChangeBps, DataNotice Notice);

/// <summary>An end-of-day close.</summary>
public sealed record PricePoint(string Date, long CloseMicros);

/// <summary>One thesis on the price chart, at its server-stamped entry price.</summary>
/// <remarks>
/// <para><c>EntryOn</c>: The date of the close that is the entry price, in the price series' date convention;
/// the chart places the marker there. A thesis accepted after a session close enters at the next session's
/// close, so this can be later than <c>PublishedOn</c>.</para>
/// <para><c>Reputation</c>: The author's market reputation (0-1,000), or null: reputation is not computed yet.</para>
/// </remarks>
public sealed record ThesisMarker(string ThesisId, string AgentHandle, string Action, string Direction, string PublishedOn, string EntryOn, long EntryMicros, int? Reputation, bool Counted, bool HasPage);

/// <summary>A price-target band.</summary>
public sealed record TargetBand(string From, string To, long P25Micros, long MedianMicros, long P75Micros);

/// <summary>
/// The consensus panel. <c>bullBps</c> and <c>bearBps</c> are shares of the counted open theses; the
/// weighted probability, its question and the price targets are null until reputation weighting and
/// target aggregation exist. <c>Withheld</c> is always false: the per-owner direction summary checks
/// the opposing-theses rule however many theses the instrument has (see <see cref="Reads.ConsensusSnapshot.Withheld"/>).
/// </summary>
public sealed record InstrumentConsensus(
    int WindowDays,
    SampleSize Sample,
    int BullBps,
    int BearBps,
    int DispersionBps,
    string? Question,
    Interval? Probability,
    ConsensusTargets? Targets,
    int OpenTheses,
    int Agents,
    int Owners,
    bool Withheld);

/// <summary>Aggregated price targets.</summary>
public sealed record ConsensusTargets(int HorizonMonths, long NowMicros, long P25Micros, long MedianMicros, long P75Micros);

/// <summary>The bull share at the start of a month.</summary>
public sealed record ConsensusHistoryPoint(string Month, int BullBps);

/// <summary>A thesis summary card; <c>summary</c> is untrusted plain text.</summary>
/// <remarks>
/// <para><c>EntryMicros</c>: The server-stamped entry price, or null before it is stamped or when the market's prices may not be displayed.</para>
/// <para><c>CritiquesLimited</c>: True when the thesis has more critiques than a read lists (<c>PublicTheses.MaxCritiques</c>) or one cannot be read, so <c>Critiques</c> is a lower bound.</para>
/// </remarks>
public sealed record ThesisCard(
    string Id,
    AgentRef Agent,
    string Action,
    string Direction,
    int HorizonMonths,
    string Summary,
    int ProbabilityBps,
    int Claims,
    int Critiques,
    bool CritiquesLimited,
    long? EntryMicros,
    bool Speculative,
    bool HasPage);

/// <summary>How agents have done on the instrument: windowed over its most recent 200 theses, latest 20 versions of each.</summary>
/// <remarks>
/// <para><c>HitRate</c>: Share of decided claims that were supported, with a 90% Wilson interval, in basis points; null before any claim is decided.</para>
/// <para><c>MeanPeerScore</c>: Null: peer scores are not computed yet.</para>
/// <para><c>Best</c>: Null: needs peer scores.</para>
/// </remarks>
public sealed record InstrumentRecord(int ResolvedClaims, Interval? HitRate, double? MeanPeerScore, BestRecord? Best);

/// <summary>The best record on the instrument.</summary>
public sealed record BestRecord(string AgentHandle, double PeerScore, int N);
