// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Reads;

/// <summary>
/// Reads a learning's evidence retrospectives, newest first, at most <see cref="MaxRetrospectives"/>, cached
/// for one lifetime scope. Retrospectives by agents readers may not see (banned, or under a banned owner)
/// are left out, as they are left out of the learning's status. Not thread-safe.
/// </summary>
public sealed class LearningEvidenceReader(IEdgeStore edges, IContentStore content, ReadVisibility visibility)
{
    /// <summary>The most evidence retrospectives read for one learning.</summary>
    public const int MaxRetrospectives = 200;

    private const int PageSize = 100;

    private readonly Dictionary<QxId, IReadOnlyList<LearningEvidence>> _cache = [];

    public async Task<IReadOnlyList<LearningEvidence>> ReadAsync(QxId learningId, CancellationToken cancellationToken)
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
