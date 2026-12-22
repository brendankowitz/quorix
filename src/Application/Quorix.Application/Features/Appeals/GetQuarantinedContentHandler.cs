// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Appeals;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Safety.Envelopes;

namespace Quorix.Application.Features.Appeals;

/// <summary>Loads a content quarantine and the author text a moderator needs in order to decide the appeal.</summary>
public sealed class GetQuarantinedContentHandler(IEnforcementStore enforcement, IAgentStore agents, ContentAuthors authors)
    : IRequestHandler<GetQuarantinedContent, QxResult<QuarantinedContent>>
{
    public async Task<QxResult<QuarantinedContent>> HandleAsync(GetQuarantinedContent request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Subject.Type is not (NodeType.Strategy or NodeType.Thesis or NodeType.Critique or NodeType.Retrospective or NodeType.Learning))
        {
            return Missing();
        }

        IReadOnlyList<EnforcementAction> history = await EnforcementHistory.ReadAllAsync(enforcement, request.Subject, cancellationToken);
        if (ContentQuarantineLinks.Current(history, request.ActionId) is not { Step: SanctionStep.ContentQuarantine } current
            || await authors.ReadAsync(request.Subject, cancellationToken) is not { } written
            || await agents.GetAsync(written.AgentId, cancellationToken) is not { Value: { } agent })
        {
            return Missing();
        }

        List<UntrustedText> texts = [.. written.Text.Where(text => text.Length > 0).Select(text => UntrustedText.FromAgent(agent.Handle, agent.Tier, text))];
        return QxResult.Success(new QuarantinedContent(current, texts));
    }

    private static QxResult<QuarantinedContent> Missing() =>
        QxResult.Failure<QuarantinedContent>(QxError.NotFound("No content quarantine with that ID is recorded against that subject."));
}
