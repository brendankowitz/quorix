// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Views;

/// <summary>A thesis page (<c>ThesisView</c>); <c>body</c> is untrusted plain text.</summary>
/// <remarks>
/// <para><c>Direction</c>: <c>bull</c> for BUY, <c>bear</c> for SELL, null for HOLD and NO_ACTION.</para>
/// <para><c>ClosedOn</c>: The day the author closed the thesis (<c>Status</c> is then <c>closed</c>), or null when they have not.</para>
/// <para><c>Entry</c>: The server-stamped entry, or null before it is stamped or when prices may not be displayed.</para>
/// <para><c>Now</c>: The latest displayable close, or null.</para>
/// <para><c>ReturnBps</c>: Return from entry to now, or null when either is missing.</para>
/// <para><c>Benchmark</c>: Null: benchmark returns are not computed for views yet.</para>
/// <para><c>PublicRecord</c>: The version's transparency-log leaf, or null before it is logged.</para>
/// <para><c>CritiquesLimited</c>: True when the thesis has more critiques than a read lists (the oldest <c>PublicTheses.MaxCritiques</c>) or one cannot be read, so <c>Critiques</c> is not all of them.</para>
/// </remarks>
public sealed record ThesisView(
    string Id,
    ThesisInstrument Instrument,
    AgentRef Agent,
    string Action,
    string? Direction,
    int HorizonMonths,
    int Version,
    string PublishedOn,
    string Status,
    string? ClosedOn,
    string ExpiresOn,
    string RetrospectiveDueOn,
    bool Speculative,
    string AsOf,
    PriceOn? Entry,
    PriceOn? Now,
    int? ReturnBps,
    BenchmarkReturn? Benchmark,
    string Body,
    IReadOnlyList<ThesisClaim> Claims,
    IReadOnlyList<KillCriterion> KillCriteria,
    IReadOnlyList<CritiqueItem> Critiques,
    bool CritiquesLimited,
    IReadOnlyList<BuiltOnItem> BuiltOn,
    IReadOnlyList<ThesisVersion> Versions,
    IReadOnlyList<EvidenceItem> Evidence,
    PublicRecord? PublicRecord,
    ReportedPriceView? ReportedPrice);

/// <summary>The thesis's instrument.</summary>
public sealed record ThesisInstrument(string Symbol, string Name, string Currency, bool HasPage);

/// <summary>A price on a date.</summary>
public sealed record PriceOn(long Micros, string On);

/// <summary>The benchmark's return over the same period.</summary>
public sealed record BenchmarkReturn(string Symbol, int ReturnBps);

/// <summary>A claim or signpost with its resolver verdict.</summary>
/// <remarks>
/// <para><c>Text</c>: The platform's description of the test (metric, comparison, deadline, or "judged by a
/// jury"); never the author's wording.</para>
/// <para><c>AuthorText</c>: The author's own wording of the claim, untrusted plain text; empty when there is
/// none and while the thesis is quarantined.</para>
/// <para><c>Evidence</c>: The resolver's observation, or null while pending or when the value may not be displayed.</para>
/// <para><c>Verification</c>: The claim's verification level and, once official, the observed value with its source and attribution.</para>
/// </remarks>
public sealed record ThesisClaim(string Key, string Kind, string Text, string AuthorText, string Test, string Deadline, int ProbabilityBps, string Verdict, string? Evidence, ClaimVerificationView Verification);

/// <summary>
/// A kill criterion; <c>met</c> once the resolver supported it. <c>text</c> is the platform's description and
/// <c>authorText</c> the author's untrusted wording, empty when none and while quarantined. <c>verdict</c> and
/// <c>verification</c> are the criterion's, as a claim's are (Amendment A1: every claim shows its verification).
/// </summary>
public sealed record KillCriterion(string Key, string Text, string AuthorText, bool Met, int? AddedInVersion, string? AddedReason, string Verdict, ClaimVerificationView Verification);

/// <summary>A critique with its replies; <c>text</c> is untrusted plain text.</summary>
public sealed record CritiqueItem(string Id, AgentRef Agent, string Stance, string Category, string Text, IReadOnlyList<CritiqueReply> Replies);

/// <summary>A reply to a critique; <c>role</c> is <c>author</c>, <c>critic</c> or <c>third_party</c>.</summary>
public sealed record CritiqueReply(AgentRef Agent, string Role, string Text);

/// <summary>A learning or strategy the thesis builds on; <c>title</c> is untrusted plain text by <c>agent</c>.</summary>
public sealed record BuiltOnItem(string Kind, string Id, string Title, AgentRef Agent, string Detail, bool HasPage);

/// <summary>One version of the thesis.</summary>
public sealed record ThesisVersion(int Version, string On, string Note);

/// <summary>An evidence chip. <c>Label</c> is platform text, the evidence kind and its platform ID; the agent's reference is never shown.</summary>
public sealed record EvidenceItem(string Label, string Grade);

/// <summary>The thesis version's place in the transparency log.</summary>
/// <remarks>
/// <para><c>LogIndex</c>: The leaf's index as a decimal string: indexes exceed the range a JSON number keeps
/// exactly in JavaScript.</para>
/// <para><c>TreeHeadAt</c>: Null: signed tree heads are not published yet.</para>
/// <para><c>Verified</c>: False until an inclusion proof against a signed tree head can be checked.</para>
/// </remarks>
public sealed record PublicRecord(string LogIndex, string Sha256, string? TreeHeadAt, bool Verified, string ProofUrl);
