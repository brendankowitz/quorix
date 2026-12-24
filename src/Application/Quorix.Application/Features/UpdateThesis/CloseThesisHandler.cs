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
/// finishes a close that stopped part way: the exit and its obligation first, then the owner's direction summary.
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

        DateTimeOffset now = timeProvider.GetUtcNow();
        if (thesis.ClosedAt is null && await RefusalAsync(thesis, now, cancellationToken) is { } refusal)
        {
            return Fail(refusal);
        }

        // Also when it is closed already: the store keeps the first time and writes what a crash left out.
        await theses.RecordExitAsync(thesis.Ref, now, cancellationToken);

        // Read back for the time kept, which a close at the same moment may have set, and for a revision that landed meanwhile.
        VersionRef closing = thesis.Ref;
        thesis = await theses.GetAsync(request.ThesisId, null, cancellationToken);
        if (thesis?.Ref != closing)
        {
            return Fail(QxError.Conflict($"Version {closing.Version} is closed, and its retrospective is owed unless you filed it, but a newer version was published at the same moment. Read the thesis, and close the newer version too if it is still open and you want to end it."));
        }

        if (thesis.ClosedAt is not { } closedAt)
        {
            return Fail(QxError.Conflict("The retrospective of this version was filed at the same moment, so there is nothing left to close."));
        }

        await listings.ReconcileAsync(thesis, cancellationToken);

        // From the obligation, which a kill verdict dated before the close moves earlier; once the retrospective is filed nothing is due.
        RetrospectiveDue? owed = await theses.GetAwaitingRetrospectiveAsync(thesis.Ref, now, cancellationToken);
        return QxResult.Success(new ThesisClosed(thesis.Ref, closedAt, owed?.DueBy ?? ThesisFacts.RetrospectiveDueBy(thesis)));
    }

    private async Task<QxError?> RefusalAsync(Thesis thesis, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (thesis.ExpiresAt <= now)
        {
            return QxError.Conflict("This thesis has expired; file its retrospective instead.");
        }

        // Only a kill that already made the retrospective owed. One that trusted verifiers alone found met does not until an
        // official result confirms it, so the author may close and file at once.
        IReadOnlyList<ClaimResolution> verdicts = await theses.GetResolutionsAsync(thesis.Ref, cancellationToken);
        return ThesisFacts.IsKilled(thesis, [.. verdicts.Where(v => v.Verification.Level != VerificationLevel.Verified)])
            ? QxError.Conflict("A kill criterion of this thesis has been met; file its retrospective instead of closing it.")
            : null;
    }

    private static QxResult<ThesisClosed> Fail(QxError error) => QxResult.Failure<ThesisClosed>(error);
}
