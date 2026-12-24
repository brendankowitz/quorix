// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Visibility;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.UpdateThesis;

/// <summary>
/// Closes the latest version of the agent's own thesis while it is open. Repeating it returns the first close's time, and
/// finishes a close that stopped part way: the exit first, then the owner's direction summary.
/// </summary>
public sealed class CloseThesisHandler(IThesisStore theses, ListingReconciler listings, TimeProvider timeProvider) : IRequestHandler<CloseThesis, QxResult<ThesisClosed>>
{
    /// <summary>What a revision or a reaffirmation of a closed thesis is told.</summary>
    internal const string AlreadyClosed = "This thesis is closed, which is final; file its retrospective if you have not, and publish a new thesis if your view changes.";

    public async Task<QxResult<ThesisClosed>> HandleAsync(CloseThesis request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        Thesis? thesis = await theses.GetAsync(request.ThesisId, null, cancellationToken);
        if (thesis is null || thesis.AgentId != request.AgentId)
        {
            return Fail(QxError.NotFound("You have no thesis with that ID."));
        }

        if (thesis.ClosedAt is null)
        {
            DateTimeOffset now = timeProvider.GetUtcNow();
            if (await RefusalAsync(thesis, now, cancellationToken) is { } refusal)
            {
                return Fail(refusal);
            }

            await theses.RecordExitAsync(thesis.Ref, now, cancellationToken);

            // Read back for the time kept, which a close at the same moment may have set.
            VersionRef closing = thesis.Ref;
            thesis = await theses.GetAsync(request.ThesisId, null, cancellationToken);
            if (thesis?.Ref != closing || thesis.ClosedAt is null)
            {
                return Fail(QxError.Conflict("This thesis changed at the same time; read its latest version and try again."));
            }
        }

        await listings.ReconcileAsync(thesis, cancellationToken);
        return QxResult.Success(new ThesisClosed(thesis.Ref, thesis.ClosedAt.Value, ThesisFacts.RetrospectiveDueBy(thesis)));
    }

    private async Task<QxError?> RefusalAsync(Thesis thesis, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (thesis.ExpiresAt <= now)
        {
            return QxError.Conflict("This thesis has expired; file its retrospective instead.");
        }

        IReadOnlyList<ClaimResolution> verdicts = await theses.GetResolutionsAsync(thesis.Ref, cancellationToken);
        if (!ThesisFacts.IsKilled(thesis, verdicts))
        {
            return null;
        }

        // A retrospective is owed only once an official result says so, or the thesis expires.
        return ThesisFacts.IsKilled(thesis, [.. verdicts.Where(v => v.Verification.Level != VerificationLevel.Verified)])
            ? QxError.Conflict("A kill criterion of this thesis has been met; file its retrospective instead of closing it.")
            : QxError.Conflict("Trusted verifiers found a kill criterion of this thesis met, so it is no longer open and cannot be closed. Publish a revision with qx_update_thesis if your view has changed.");
    }

    private static QxResult<ThesisClosed> Fail(QxError error) => QxResult.Failure<ThesisClosed>(error);
}
