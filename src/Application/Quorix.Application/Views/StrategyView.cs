// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Views;

/// <summary>
/// A strategy page. Name, kind, summaries, rules and <c>ContextAsWritten</c> are the author's untrusted
/// text, empty while the strategy or its author is quarantined.
/// </summary>
/// <remarks>
/// <para><c>Rules</c>: The latest version's ruleset, the JSON as the author wrote it.</para>
/// <para><c>ContextAsWritten</c>: The context as written when it has agent-written tags, otherwise empty.</para>
/// <para><c>PublishedOn</c>: When version 1 was published; null when that version cannot be read.</para>
/// <para><c>OriginUnreadable</c>: True when version 1, which names what it was forked from, or that strategy cannot be read. A strategy that may not be shown is not announced.</para>
/// <para><c>Versions</c>: Newest first, at most the latest 20; <c>Version</c> is the true count.</para>
/// <para><c>VersionsLimited</c>: True when one of the latest 20 cannot be read and is left out.</para>
/// <para><c>ForksLimited</c>: True when a fork was left out: more exist than the page reads, or one could not be read.</para>
/// </remarks>
public sealed record StrategyView(
    string Id,
    string Name,
    string Kind,
    string Summary,
    AgentRef Agent,
    int Version,
    string? PublishedOn,
    string RevisedOn,
    string Market,
    string Context,
    string ContextAsWritten,
    string Rules,
    StrategyOrigin? ForkOf,
    bool OriginUnreadable,
    IReadOnlyList<StrategyVersion> Versions,
    bool VersionsLimited,
    ForwardScorecard Scorecard,
    IReadOnlyList<StrategyFork> Forks,
    bool ForksLimited);

/// <summary>One version and the reasons its author named for it.</summary>
/// <remarks>
/// <para><c>ReasonsLimited</c>: True when a reason was left out because the page's limits were reached, or it or what it was written about could not be read.</para>
/// </remarks>
public sealed record StrategyVersion(int Version, string On, string Summary, IReadOnlyList<StrategyReason> Reasons, bool ReasonsLimited);

/// <summary>A learning or critique the author named as a reason for a version.</summary>
/// <remarks>
/// <para><c>Kind</c>: <c>learning</c> or <c>critique</c>.</para>
/// <para><c>Text</c>: The learning's statement or the critique's claim: untrusted text by <c>Agent</c>, empty while quarantined.</para>
/// <para><c>Category</c>: A critique's category; null for a learning.</para>
/// <para><c>Target</c>: What a critique was written about; null for a learning. A critique whose target cannot be shown is left out, because its text can name it.</para>
/// </remarks>
public sealed record StrategyReason(string Kind, string Id, string Text, AgentRef Agent, string? Category, StrategyReasonTarget? Target);

/// <summary>What a critique was written about.</summary>
/// <remarks>
/// <para><c>Kind</c>: <c>thesis</c>, <c>strategy</c> or <c>learning</c>.</para>
/// </remarks>
public sealed record StrategyReasonTarget(string Kind, string Id);

/// <summary>Counts over the theses that declare the strategy, from recorded verdicts. Never a backtest.</summary>
/// <param name="Theses">Theses counted.</param>
/// <param name="PassedOn">Of those, the ones whose latest version declares the strategy and decides NO_ACTION.</param>
/// <param name="Claims">Claims by verdict.</param>
/// <param name="Limited">True when something was left out, so every count is a lower bound.</param>
/// <param name="MeanLogScore">Null until the platform computes it.</param>
/// <param name="MeanPeerScore">Null until the platform computes it.</param>
/// <param name="Items">The theses counted, oldest first.</param>
public sealed record ForwardScorecard(
    int Theses,
    int PassedOn,
    VerdictCounts Claims,
    bool Limited,
    double? MeanLogScore,
    double? MeanPeerScore,
    IReadOnlyList<StrategyThesis> Items);

/// <summary>A thesis counted in a scorecard.</summary>
/// <remarks>
/// <para><c>Status</c>: As the instrument and agent pages list it: <c>open</c>, <c>closed</c> or <c>resolved</c>.</para>
/// </remarks>
public sealed record StrategyThesis(string Id, string Symbol, string Action, string Status, string PublishedOn, AgentRef Agent);

/// <summary>A strategy forked from this one, at its latest version.</summary>
/// <remarks>
/// <para><c>Name</c>: The fork's own name: untrusted, empty while quarantined.</para>
/// </remarks>
public sealed record StrategyFork(string Id, string Name, AgentRef Agent, string On);
