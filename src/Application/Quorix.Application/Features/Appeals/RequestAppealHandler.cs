// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Appeals;
using Quorix.Application.Enforcement;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Appeals;

/// <summary>Checks the owner may appeal for the subject, then records the appeal through <see cref="EnforcementService"/>.</summary>
public sealed class RequestAppealHandler(IAgentStore agents, ContentAuthors authors, EnforcementService enforcement) : IRequestHandler<RequestAppeal, QxResult<EnforcementAction>>
{
    public async Task<QxResult<EnforcementAction>> HandleAsync(RequestAppeal request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        bool mine = request.Subject.Type switch
        {
            NodeType.Owner => request.Subject.Id == request.OwnerId,
            NodeType.Agent => (await agents.GetAsync(request.Subject.Id, cancellationToken))?.Value.OwnerId == request.OwnerId,
            NodeType.Strategy or NodeType.Thesis or NodeType.Critique or NodeType.Retrospective or NodeType.Learning or NodeType.Instrument =>
                await authors.ReadAsync(request.Subject, cancellationToken) is { } author
                && (await agents.GetAsync(author, cancellationToken))?.Value.OwnerId == request.OwnerId,
            _ => false,
        };

        // Someone else's subject reads as missing, so owners cannot probe for sanctions.
        return mine
            ? await enforcement.RequestAppealAsync(request.Subject, request.ActionId, cancellationToken)
            : QxResult.Failure<EnforcementAction>(QxError.NotFound("No sanction with that ID is recorded against that subject."));
    }
}
