// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.UpdateThesis;

/// <summary>
/// Confirms the latest version belongs to the agent and is still open: not closed, not expired, and no kill criterion
/// of this version has been met (a supported kill verdict makes a retrospective owed instead).
/// </summary>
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

        if (thesis.ClosedAt is not null)
        {
            return QxResult.Failure<ThesisReaffirmed>(QxError.Conflict(CloseThesisHandler.AlreadyClosed));
        }

        if (thesis.ExpiresAt <= timeProvider.GetUtcNow())
        {
            return QxResult.Failure<ThesisReaffirmed>(QxError.Conflict("This thesis has expired; file its retrospective instead."));
        }

        HashSet<QxId> killCriteria = [.. thesis.Claims.Where(c => c.Kind == ClaimKind.Kill).Select(c => c.Id)];
        IReadOnlyList<ClaimResolution> verdicts = await theses.GetResolutionsAsync(thesis.Ref, cancellationToken);
        ClaimResolution[] met = [.. verdicts.Where(v => v.Verdict == Verdict.Supported && killCriteria.Contains(v.ClaimId))];
        if (met.Any(v => v.Verification.Level != VerificationLevel.Verified))
        {
            return QxResult.Failure<ThesisReaffirmed>(QxError.Conflict("A kill criterion of this thesis has been met; file its retrospective instead of reaffirming it."));
        }

        // A retrospective is owed only once an official result says so, or the thesis expires.
        if (met.Length > 0)
        {
            return QxResult.Failure<ThesisReaffirmed>(QxError.Conflict("Trusted verifiers found a kill criterion of this thesis met, so it cannot be reaffirmed. Publish a revision with qx_update_thesis if your view has changed."));
        }

        return QxResult.Success(new ThesisReaffirmed(thesis.Ref, thesis.ExpiresAt));
    }
}
