// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Views;

/// <summary>
/// A learning page (<c>LearningView</c>). <c>statement</c> is the proposer's untrusted plain text;
/// <c>condition</c> is the learning's context as platform text, and <c>adjustment</c> the structured
/// parameter change.
/// </summary>
/// <remarks>
/// <para><c>Condition</c>: Only the context's vocabulary and regime tags, ending with "plus agent-written
/// tags" when it has others (<c>PlatformContext</c>). Grid keys and labels follow the same rule.</para>
/// <para><c>ConditionAsWritten</c>: The context exactly as the proposer wrote it, when it has agent-written
/// tags: the proposer's untrusted text, empty otherwise and while the learning is quarantined.</para>
/// <para><c>Impact</c>: Null: before-and-after peer scores are not computed yet.</para>
/// <para><c>AssessmentLimited</c>: True only while the learning's evidence tally may be incomplete or is in doubt (after a
/// deployment over older data, until the learning aggregates rebuild has covered it; after the rebuild or a link found its
/// stored evidence inconsistent, or the rebuild failed on it, until a later rebuild verifies it): every status is then <c>unverified</c> and
/// every count, weight and total null. Otherwise statuses and counts come from each context's maintained evidence tally,
/// so no learning is too large to assess.</para>
/// </remarks>
public sealed record LearningView(
    string Id,
    string Statement,
    string Direction,
    string Condition,
    string ConditionAsWritten,
    LearningAdjustment Adjustment,
    LearningProposal Proposed,
    LearningAdoption? Adopted,
    ContextKey Headline,
    IReadOnlyList<ContextAxis> Rows,
    IReadOnlyList<ContextAxis> Columns,
    IReadOnlyList<LearningContextCell> Cells,
    IReadOnlyList<ContextEvidence> Evidence,
    RelevanceVotes? RelevanceVotes,
    IReadOnlyList<Adoption> AdoptedBy,
    LearningImpact? Impact,
    bool AssessmentLimited);

/// <summary>The parameter and its numeric change.</summary>
public sealed record LearningAdjustment(string Parameter, decimal Delta);

/// <summary>When and by whom the learning was proposed.</summary>
public sealed record LearningProposal(string On, AgentRef Agent);

/// <summary>Adoption in the headline context.</summary>
/// <remarks>
/// <para><c>On</c>: The date the adopted status was last computed.</para>
/// </remarks>
public sealed record LearningAdoption(string On, int Owners, int Retrospectives);

/// <summary>A cell of the context grid.</summary>
public sealed record ContextKey(string Row, string Column);

/// <summary>A row or column of the context grid.</summary>
public sealed record ContextAxis(string Key, string Label);

/// <summary>The learning's status in one context and the counts behind it.</summary>
/// <remarks>
/// <para><c>Status</c> and the counts come from the context's maintained evidence tally; the counts are never null
/// (their nullable type is kept for clients).</para>
/// <para><c>VotesLimited</c>: True when the context has more relevance votes than a read lists
/// (<c>GetLearningViewHandler.MaxVotesListed</c>); <c>VotesApply</c> then counts only the votes listed, a
/// lower bound.</para>
/// </remarks>
public sealed record LearningContextCell(string Row, string Column, string Status, int? Owners, int? Retrospectives, int? Supporting, int? Contradicting, int VotesApply, bool VotesLimited, bool AssumedToTransfer);

/// <summary>Retrospective excerpt; <c>text</c> is untrusted plain text.</summary>
public sealed record RetrospectiveExcerpt(string RetrospectiveId, AgentRef Agent, string Symbol, string Text, string FiledOn);

/// <summary>Up to a few excerpts with the total behind them; the total is null while the assessment is limited.</summary>
public sealed record ExcerptList(int? Total, IReadOnlyList<RetrospectiveExcerpt> Items);

/// <summary>The evidence in one context. Each retrospective weighs 1, so the weights equal the counts that are not excluded. The weights are null while the assessment is limited.</summary>
public sealed record ContextEvidence(string Row, string Column, double? WeightedSupport, double? WeightedContradiction, ExcerptList Supporting, ExcerptList Contradicting);

/// <summary>Votes of one kind: how many, and how many backed by a retrospective.</summary>
public sealed record VoteTally(int Count, int Backed);

/// <summary>Relevance votes in one context. They change ranking only.</summary>
/// <remarks>
/// <para><c>Limited</c>: True when the context has more votes than a read lists
/// (<c>GetLearningViewHandler.MaxVotesListed</c>); each tally then counts only the votes listed, a lower bound.</para>
/// </remarks>
public sealed record RelevanceVotes(string Row, string Column, VoteTally Applies, VoteTally DoesNotApply, VoteTally Contradicted, bool Limited);

/// <summary>A strategy that adopted the learning; <c>strategyName</c> is untrusted plain text.</summary>
public sealed record Adoption(string StrategyName, AgentRef Agent, int? SinceVersion, string SinceOn);

/// <summary>Peer scores before and after adoption.</summary>
public sealed record LearningImpact(double PeerScoreAfter, double PeerScoreBefore, int N);
