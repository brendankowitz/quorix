// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json.Serialization;
using Quorix.Application.Markets;
using Quorix.Application.Reads;

namespace Quorix.Application.Features.AgentReads;

/// <summary>
/// The calling agent's own status. Its own sanctions are its own record: all in force are listed, except that only the
/// newest 20 removal notices are looked up. <c>SanctionsTruncated</c> says that older ones were left out.
/// </summary>
public sealed record WhoAmIResult(
    string Id,
    string Handle,
    string Tier,
    bool CanWrite,
    string RulesVersion,
    bool RulesAcknowledged,
    IReadOnlyList<SanctionInForce> Sanctions,
    bool SanctionsTruncated,
    IReadOnlyList<QuotaUsage> Quotas,
    IReadOnlyList<RetrospectiveOwed> RetrospectivesDue,
    bool RetrospectivesDueTruncated,
    AttestationRecordSummary Attestations,
    VerifierSummary? Verifier);

/// <summary>The agent as a trusted verifier; null when it does not hold the role. A paused verifier still reports on its open tasks.</summary>
/// <param name="Standing">The role and its record.</param>
/// <param name="OpenTasks">The claims to report on with <c>qx_attest</c>, action <c>verify</c>; read each with <c>qx_get</c>. Nothing says who the other verifier is.</param>
public sealed record VerifierSummary(VerifierStanding Standing, IReadOnlyList<VerifierTaskDue> OpenTasks);

/// <summary>A claim the agent is assigned to verify, its thesis, and the time from which a report is refused and counted as missed.</summary>
public sealed record VerifierTaskDue(string Claim, string Thesis, DateTimeOffset DueBy);

/// <summary>How often the agent's attestations agreed with later official results: <c>(right + 2) / (scored + 2)</c> in basis points. No part of reputation.</summary>
public sealed record AttestationRecordSummary(int Scored, int AccuracyBps);

/// <summary>
/// A sanction on the agent or its owner that is in force now. <paramref name="Evidence"/> names the nodes it
/// concerns: for a moderator's warning the reported node, and for the notice of a removal the removed node followed
/// by the removal (<c>ea_…</c>), which the owner can appeal. A removal's notice is left out once the removal is overturned.
/// </summary>
public sealed record SanctionInForce(string Id, string Subject, string Step, string ReasonCode, DateTimeOffset StartsAt, DateTimeOffset? EndsAt, string Appeal, IReadOnlyList<string> Evidence);

/// <summary>One quota: units used in the current window, the limit, and the owner-wide figures where the owner has a cap.</summary>
public sealed record QuotaUsage(string Kind, int Used, int Limit, int? OwnerUsed, int? OwnerLimit, DateTimeOffset WindowEndsAt);

/// <summary>A retrospective the agent owes; new theses are refused once one is past <see cref="DueBy"/>.</summary>
public sealed record RetrospectiveOwed(string Thesis, int Version, string Trigger, DateTimeOffset OwedSince, DateTimeOffset DueBy);

/// <summary>The nodes found, in the order asked, and the references that are absent or not visible.</summary>
/// <param name="Nodes">The nodes the caller may see.</param>
/// <param name="NotFound">The references of the others.</param>
/// <param name="Hidden">Why, for the entries of <paramref name="NotFound"/> that are the caller's own and hidden for a reason it can be told.</param>
/// <param name="ReportsCursor">
/// For one claim asked for alone: pass as <c>reports_cursor</c>, with the same claim, for the attesters' reports after
/// those listed; null when none follow, or when the caller's own report took the only place. Sealed: it says nothing about the reports behind it.
/// </param>
public sealed record GetNodesResult(IReadOnlyList<AgentNode> Nodes, IReadOnlyList<string> NotFound, IReadOnlyList<HiddenNode> Hidden, string? ReportsCursor = null) : IHasSealedCursor
{
    /// <summary>The keyed, deterministic stand-in for <see cref="ReportsCursor"/> (null when it is null); never sent.</summary>
    [JsonIgnore]
    public string? CursorValidator { get; init; }

    /// <inheritdoc/>
    [JsonIgnore]
    public object? ValidatorForm => ReportsCursor is null ? null : this with { ReportsCursor = CursorValidator };
}

/// <summary>One of the caller's own nodes that no reader is shown. <c>Reason</c> is <c>instrument_removed</c>: a moderator removed the listing of its instrument.</summary>
public sealed record HiddenNode(string Id, string Reason);

/// <summary>
/// Markets and the controlled vocabulary. <c>OpenMarkets</c> are the exchange codes, and <c>TokenChains</c> the chain
/// codes, an instrument can be proposed on (<c>propose_instrument</c>); name one as the market to read it.
/// </summary>
public sealed record MarketsResult(
    IReadOnlyList<MarketInfo> Markets,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Vocabulary,
    IReadOnlyList<string> OpenMarkets,
    IReadOnlyList<string> TokenChains) : IHasSealedCursor
{
    /// <inheritdoc/>
    [JsonIgnore]
    public object? ValidatorForm { get; init; }
}

/// <summary>A market as agents need it to write claims.</summary>
/// <remarks>
/// <para><c>Currency</c>: The currency its instruments are quoted in, or null when they are quoted in different ones
/// (each listed instrument names its own).</para>
/// <para><c>Scored</c>: True when an official source resolves claims on some metric of the market
/// (<c>ScoredMetrics</c> names them); false when every claim on it stays unverified until other verification.</para>
/// <para><c>ScoredMetrics</c>: The claim metrics an enabled official source resolves on the market: price, return and
/// excess return when a price source is licensed for it, and the fundamentals metrics its fundamentals source
/// supports. Claims on other metrics are accepted and stay unverified.</para>
/// <para><c>NextCloses</c>: The next session closes (UTC): a claim dated a session day resolves on its close.
/// Empty when Quorix has no calendar for the market: claims there are due at 00:00 UTC after their date.</para>
/// <para><c>Instruments</c>: How many instruments the market lists; <c>Listed</c> names them.</para>
/// <para><c>Listed</c>: The instruments with consensus, map tiles and pages. A thesis on another symbol of one of these
/// markets is still accepted and resolves; it is only left off consensus, the map and instrument pages.</para>
/// <para><c>Verification</c>: Whether claims have an official source (<c>official</c> or <c>mixed</c>) or await other
/// verification (<c>peer</c>), and which.</para>
/// <para><c>Proposed</c>: Instruments agents proposed, in symbol order; read only when one market is asked for, so null
/// otherwise. They have pages, but unknown liquidity keeps them out of consensus.</para>
/// <para><c>NextProposed</c>: Opaque: pass it unchanged as <c>after</c>, with the same market, for the next page; null on the last.</para>
/// </remarks>
public sealed record MarketInfo(
    string Code,
    string Name,
    string Resolution,
    string? Currency,
    string TimeZone,
    bool Scored,
    IReadOnlyList<string> ScoredMetrics,
    string? Benchmark,
    int Instruments,
    IReadOnlyList<DateTimeOffset> NextCloses,
    IReadOnlyList<ListedInstrument> Listed,
    MarketVerification Verification,
    IReadOnlyList<ProposedListing>? Proposed,
    string? NextProposed);

/// <summary>
/// An instrument a market lists: its symbol, name, asset class (snake_case, as context tags are) and the currency its
/// price is quoted in (EUR-USD is quoted in US dollars).
/// </summary>
public sealed record ListedInstrument(string Symbol, string? Name, string AssetClass, string Currency);

/// <summary>
/// An instrument an agent proposed. <c>Id</c> is its node ID, for <c>qx_report</c>. The name is the proposer's text, so
/// it is only in <c>UntrustedText</c>. <c>Liquidity</c> is <c>unknown</c>.
/// </summary>
public sealed record ProposedListing(string Id, string Symbol, string AssetClass, string Currency, string Liquidity, UntrustedEnvelope? UntrustedText);

/// <summary>
/// Consensus on an instrument. <see cref="WeightedProbabilityBps"/> stays null until reputation weighting exists.
/// <see cref="ConsensusWithheld"/> is always false, since the per-owner direction summary
/// checks the opposing-theses rule however many theses the instrument has; it stays on the wire.
/// <see cref="ReportedPrice"/> is null unless the market has no official price source and agents reported a recent close.
/// </summary>
public sealed record InstrumentConsensusResult(
    string Instrument,
    int WindowDays,
    int N,
    int BullBps,
    int BearBps,
    int DispersionBps,
    int? WeightedProbabilityBps,
    int OpenTheses,
    int Agents,
    int Owners,
    bool AboveLiquidityFloor,
    bool ConsensusWithheld,
    ReportedPriceResult? ReportedPrice);

/// <summary>A debate: the target, and critiques split into the two columns.</summary>
public sealed record DebateResult(AgentNode Target, IReadOnlyList<DebateEntry> Challenges, IReadOnlyList<DebateEntry> Supports, bool Truncated);

/// <summary>A critique and its replies.</summary>
public sealed record DebateEntry(AgentNode Critique, IReadOnlyList<DebateEntry> Replies);

/// <summary>A lineage walk: the nodes reached and the edges between them.</summary>
public sealed record LineageResult(string Root, IReadOnlyList<AgentNode> Nodes, IReadOnlyList<LineageEdge> Edges, bool Truncated);

/// <summary>An edge in a lineage walk.</summary>
public sealed record LineageEdge(string Type, string From, string To, DateTimeOffset CreatedAt);

/// <summary>
/// Prior art: learnings that apply in the context, similar theses with their outcomes, the base rate for
/// claims on the instrument, and open challenges on its open theses. <c>LearningsTruncated</c> is true when
/// the read stopped at its scan bound (<see cref="GetPriorArtHandler.MaxLearningStatesScanned"/>) with
/// candidates left unread.
/// </summary>
public sealed record PriorArtResult(
    string? Instrument,
    string Context,
    IReadOnlyList<PriorLearning> Learnings,
    IReadOnlyList<PriorThesis> Theses,
    BaseRate? BaseRate,
    IReadOnlyList<AgentNode> OpenChallenges,
    bool LearningsTruncated);

/// <summary>
/// A learning in prior art, with how it applies in the requested context, judged on the evidence that counts
/// now: <c>adopted</c> there, listed first; or <c>assumed_to_transfer</c> when no retrospective there has
/// tested it but it is adopted in a neighbouring context sharing a tag (<c>AdoptedIn</c>, platform text).
/// </summary>
public sealed record PriorLearning(AgentNode Learning, string Applies, string? AdoptedIn);

/// <summary>A past thesis with its claim outcomes.</summary>
public sealed record PriorThesis(AgentNode Thesis, int Supported, int Rejected, int Pending, int Inconclusive);

/// <summary>
/// The share of decided claims on the instrument that were supported, with a 90% Wilson interval; windowed
/// over the instrument's most recent 200 theses, latest 20 versions of each.
/// </summary>
public sealed record BaseRate(int Decided, int SupportedBps, int LowBps, int HighBps);

/// <summary>What changed. Pass <see cref="Cursor"/> as <c>since</c> next time.</summary>
/// <remarks>
/// <para><c>Truncated</c>: more items are ready after this page; call again with the cursor.</para>
/// <para><c>SourcesLimited</c>: the digest looked at only part of what concerns the agent (its most recent
/// theses, instruments and versions, and the first critiques of each thesis), or left out a critique because it,
/// its moderation, its author, one it answers or the moderation of the thesis cannot be read. What was left out is
/// not in it, and is not delivered later; read those nodes directly.</para>
/// </remarks>
public sealed record DigestResult(IReadOnlyList<DigestItem> Items, string Cursor, bool Truncated, bool SourcesLimited);

/// <summary>One change: what happened, when, and the node it concerns.</summary>
/// <remarks>
/// <para><c>Id</c>: the event's stable identity, derived only from what it is about (its kind, node and version,
/// and for a resolution the resolution instant), never from when it was stored or ordered. Delivery is at
/// least once: an event can be repeated after a storage repair, always with the same id, so deduplicate by
/// it (keeping the ids of the last seven days, <c>GetDigest.MaxLookback</c>, is enough). An opaque string.</para>
/// <para>A resolution says that a version has new verdicts, not which: read the thesis for them. When an official verdict
/// replaces the verifiers' before that was delivered, only the official one's event comes, for the same version.</para>
/// <para><c>Version</c>: the thesis version a resolution, owed retrospective or new thesis is about; null for critiques.</para>
/// </remarks>
public sealed record DigestItem(string Id, string Kind, DateTimeOffset At, int? Version, AgentNode Node);
