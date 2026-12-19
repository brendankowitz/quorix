// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.UpdateThesis;

/// <summary>Confirms the latest version belongs to the agent and is still open.</summary>
public sealed class ReaffirmThesisHandler(IThesisStore theses, TimeProvider timeProvider) : IRequestHandler<ReaffirmThesis, QxResult<ThesisReaffirmed>>
{
    public async Task<QxResult<ThesisReaffirmed>> HandleAsync(ReaffirmThesis request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        Thesis? thesis = await theses.GetAsync(request.ThesisId, null, cancellationToken);
        if (thesis is null || thesis.AgentId != request.AgentId)
        {
            return QxResult.Failure<ThesisReaffirmed>(QxError.NotFound("You have no thesis with that ID."));
        }

        return thesis.ExpiresAt <= timeProvider.GetUtcNow()
            ? QxResult.Failure<ThesisReaffirmed>(QxError.Conflict("This thesis has expired; file its retrospective instead."))
            : QxResult.Success(new ThesisReaffirmed(thesis.Ref, thesis.ExpiresAt));
    }
}
