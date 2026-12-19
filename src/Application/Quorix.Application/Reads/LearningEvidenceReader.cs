// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Scoring.Learnings;

namespace Quorix.Application.Reads;

/// <summary>
/// Reads the retrospectives shown as a learning's evidence. Retrospectives by agents readers may not see
/// (banned, or under a banned owner) are left out, as they are left out of the learning's status. Not
/// thread-safe.
/// </summary>
/// <remarks>
/// A learning assessed on current evidence (<see cref="Learnings.LearningCheck.Evidence"/>) has its figures
/// taken from that complete evidence and its excerpts chosen newest first from it with
/// <see cref="ExcerptsAsync"/>. Only a learning over the assessment bound uses <see cref="SampleAsync"/>, a
/// bounded sample shown with <c>assessmentLimited</c>.
/// </remarks>
public sealed class LearningEvidenceReader(IEdgeStore edges, IContentStore content, ReadVisibility visibility)
{
    /// <summary>The most evidence links read per stance for the sample of a learning over the assessment bound.</summary>
    public const int MaxRetrospectives = 200;

    private const int PageSize = 100;

    private readonly Dictionary<QxId, IReadOnlyList<LearningEvidence>> _cache = [];

    /// <summary>
    /// Up to <paramref name="take"/> of <paramref name="candidates"/> readers may see, newest first. Each
    /// candidate is read at most once, so the cost is bounded by the candidates, which the assessment bounds.
    /// </summary>
    public async Task<IReadOnlyList<LearningEvidence>> ExcerptsAsync(IEnumerable<RetroEvidence> candidates, int take, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        List<LearningEvidence> shown = [];
        foreach (RetroEvidence candidate in candidates.OrderByDescending(e => e.At).ThenByDescending(e => e.RetrospectiveId))
        {
            if (shown.Count >= take)
            {
                break;
            }

            if (await content.GetRetrospectiveAsync(candidate.RetrospectiveId, cancellationToken) is { } retrospective
                && await visibility.AuthorAsync(retrospective.AgentId, cancellationToken) is { } author)
            {
                bool quarantined = await visibility.IsWithheldAsync(new NodeRef(NodeType.Retrospective, retrospective.Id), author, cancellationToken);
                shown.Add(new LearningEvidence(retrospective, author, candidate.Stance == EvidenceStance.Supports, quarantined));
            }
        }

        return shown;
    }

    /// <summary>
    /// A sample of a learning's evidence for a learning over the assessment bound: the first
    /// <see cref="MaxRetrospectives"/> links per stance in listing order, ordered newest first, cached for
    /// one lifetime scope. Its figures are partial and are shown only with <c>assessmentLimited</c>.
    /// </summary>
    public async Task<IReadOnlyList<LearningEvidence>> SampleAsync(QxId learningId, CancellationToken cancellationToken)
    {
        if (_cache.TryGetValue(learningId, out IReadOnlyList<LearningEvidence>? cached))
        {
            return cached;
        }

        List<LearningEvidence> evidence = [];
        NodeRef node = new(NodeType.Learning, learningId);
        foreach ((EdgeType type, bool supports) in new[] { (EdgeType.DerivedFrom, true), (EdgeType.ContradictedBy, false) })
        {
            string? token = null;
            int read = 0;
            do
            {
                Page<Edge> page = await edges.ListOutgoingAsync(node, type, PageSize, token, cancellationToken);
                read += page.Items.Count;
                foreach (Edge edge in page.Items)
                {
                    if (await content.GetRetrospectiveAsync(edge.To.Id, cancellationToken) is { } retrospective
                        && await visibility.AuthorAsync(retrospective.AgentId, cancellationToken) is { } author)
                    {
                        bool quarantined = await visibility.IsWithheldAsync(new NodeRef(NodeType.Retrospective, retrospective.Id), author, cancellationToken);
                        evidence.Add(new LearningEvidence(retrospective, author, supports, quarantined));
                    }
                }

                token = page.ContinuationToken;
            }
            while (token is not null && read < MaxRetrospectives);
        }

        IReadOnlyList<LearningEvidence> ordered = [.. evidence.DistinctBy(e => e.Retrospective.Id).OrderByDescending(e => e.Retrospective.PublishedAt)];
        _cache[learningId] = ordered;
        return ordered;
    }
}
