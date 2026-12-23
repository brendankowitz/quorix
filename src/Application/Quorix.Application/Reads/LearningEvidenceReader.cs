// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Reads;

/// <summary>
/// Reads the retrospectives shown as a learning's evidence: the newest counted ones in a context, from the evidence
/// store's counted lists, each re-checked against the reader's view as it is read, so a retrospective by an agent
/// readers may not see (banned, or under a banned owner), or filed under an owner banned since (an agent an operator
/// moved to another owner), is never shown, even before the visibility walk has taken it
/// out of the tally. Not thread-safe.
/// </summary>
public sealed class LearningEvidenceReader(ILearningEvidenceStore evidence, IContentStore content, ReadVisibility visibility)
{
    /// <summary>How many counted retrospectives a read looks at per excerpt it shows, at most.</summary>
    public const int CandidatesPerExcerpt = 4;

    // Pages, empty ones included, read for the candidates of one cell.
    private const int MaxCandidatePages = 5;

    /// <summary>
    /// Up to <paramref name="take"/> of the newest counted retrospectives of one stance in one context that readers may
    /// see. At most <paramref name="take"/> × <see cref="CandidatesPerExcerpt"/> are read, so a learning whose newest
    /// evidence is mostly hidden shows fewer excerpts rather than costing more. Evidence dated after
    /// <paramref name="asOf"/> (the instant the cell's figures were evaluated at, which leave it out of the tally) is
    /// not shown either, so the excerpts never show evidence the counts beside them do not include.
    /// </summary>
    public async Task<IReadOnlyList<LearningEvidence>> ExcerptsAsync(QxId learningId, string contextHash, bool supports, int take, DateTimeOffset asOf, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(take);
        List<LearningEvidence> shown = [];
        if (take == 0)
        {
            return shown;
        }

        // The head of the newest-first list, read across pages: a page may be short, or empty, with more behind it.
        (IReadOnlyList<CountedEvidence> candidates, _) = await PageReads.HeadAsync(
            (token, wanted) => evidence.ListCountedAsync(learningId, contextHash, supports ? EdgeType.DerivedFrom : EdgeType.ContradictedBy, wanted, token, cancellationToken),
            take * CandidatesPerExcerpt,
            MaxCandidatePages);
        foreach (CountedEvidence candidate in candidates)
        {
            if (shown.Count >= take)
            {
                break;
            }

            if (candidate.At <= asOf
                && await content.GetRetrospectiveAsync(candidate.RetrospectiveId, cancellationToken) is { } retrospective
                && await visibility.AuthorOnAsync(retrospective.AgentId, retrospective.Instrument, cancellationToken) is { } author
                && (author.Agent.OwnerId == retrospective.OwnerId || !await visibility.IsOwnerBannedAsync(retrospective.OwnerId, cancellationToken)))
            {
                bool quarantined = await visibility.IsWithheldAsync(new NodeRef(NodeType.Retrospective, retrospective.Id), author, cancellationToken);
                shown.Add(new LearningEvidence(retrospective, author, supports, quarantined));
            }
        }

        return shown;
    }
}
