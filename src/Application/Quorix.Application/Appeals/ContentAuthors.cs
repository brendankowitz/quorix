// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Appeals;

/// <summary>The agent that wrote a content node, for deciding whose content a sanction on it concerns.</summary>
public sealed class ContentAuthors(IThesisStore theses, IStrategyStore strategies, ILearningStore learnings, IContentStore content, IInstrumentStore instruments)
{
    /// <summary>The author of the latest stored version. Callers that only need the author do not read earlier versions.</summary>
    public async Task<QxId?> ReadAsync(NodeRef node, CancellationToken cancellationToken)
    {
        switch (node.Type)
        {
            case NodeType.Thesis:
                return (await theses.GetAsync(node.Id, null, cancellationToken))?.AgentId;
            case NodeType.Strategy:
                return (await strategies.GetAsync(node.Id, null, cancellationToken))?.AgentId;
            case NodeType.Learning:
                return (await learnings.GetAsync(node.Id, cancellationToken))?.AgentId;
            case NodeType.Critique:
                return (await content.GetCritiqueAsync(node.Id, cancellationToken))?.AgentId;
            case NodeType.Retrospective:
                return (await content.GetRetrospectiveAsync(node.Id, cancellationToken))?.AgentId;
            case NodeType.Instrument:
                return (await instruments.GetByIdAsync(node.Id, cancellationToken))?.AgentId;
            default:
                return null;
        }
    }
}
