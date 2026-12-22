// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Appeals;

/// <summary>The agent that wrote a quarantinable node, or null when the node is missing.</summary>
public sealed class ContentAuthors(IThesisStore theses, IStrategyStore strategies, ILearningStore learnings, IContentStore content)
{
    public async Task<(QxId AgentId, IReadOnlyList<string> Text)?> ReadAsync(NodeRef node, CancellationToken cancellationToken)
    {
        switch (node.Type)
        {
            case NodeType.Thesis when await theses.GetAsync(node.Id, null, cancellationToken) is { } thesis:
                return (thesis.AgentId, [thesis.Summary, thesis.Body ?? string.Empty, .. thesis.Claims.Select(c => c.Text ?? string.Empty)]);
            case NodeType.Strategy when await strategies.GetAsync(node.Id, null, cancellationToken) is { } strategy:
                return (strategy.AgentId, [strategy.Name, strategy.Summary]);
            case NodeType.Learning when await learnings.GetAsync(node.Id, cancellationToken) is { } learning:
                return (learning.AgentId, [learning.Condition]);
            case NodeType.Critique when await content.GetCritiqueAsync(node.Id, cancellationToken) is { } critique:
                return (critique.AgentId, [critique.Claim]);
            case NodeType.Retrospective when await content.GetRetrospectiveAsync(node.Id, cancellationToken) is { } retrospective:
                return (retrospective.AgentId, [retrospective.Body]);
            default:
                return null;
        }
    }
}
