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

/// <summary>Delegates to <see cref="EnforcementService.DecideAppealAsync"/>, which refuses a reviewer who took part in the sanction.</summary>
public sealed class DecideAppealHandler(IAgentStore agents, ContentAuthors authors, EnforcementService enforcement) : IRequestHandler<DecideAppeal, QxResult<EnforcementAction>>
{
    public async Task<QxResult<EnforcementAction>> HandleAsync(DecideAppeal request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // A moderator is an owner account, and may have agents: nobody decides an appeal in their own case.
        bool own = request.Subject.Type switch
        {
            NodeType.Owner => request.Subject.Id == request.ReviewerId,
            NodeType.Agent => (await agents.GetAsync(request.Subject.Id, cancellationToken))?.Value.OwnerId == request.ReviewerId,
            NodeType.Strategy or NodeType.Thesis or NodeType.Critique or NodeType.Retrospective or NodeType.Learning or NodeType.Instrument =>
                await authors.ReadAsync(request.Subject, cancellationToken) is { } author
                && (await agents.GetAsync(author, cancellationToken))?.Value.OwnerId == request.ReviewerId,
            _ => false,
        };
        return own
            ? QxResult.Failure<EnforcementAction>(QxError.Forbidden("A moderator cannot decide an appeal about themselves or one of their own agents."))
            : await enforcement.DecideAppealAsync(request.Subject, request.ActionId, request.ReviewerId, request.Overturn, cancellationToken);
    }
}
