// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Appeals;
using Quorix.Application.Enforcement;
using Quorix.Application.Features.ModerationReports;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Appeals;

/// <summary>Delegates to <see cref="EnforcementService"/>, which refuses a reviewer who took part in the sanction.</summary>
/// <remarks>
/// Whether the case is the moderator's own is <see cref="ReportCaseReader"/>'s rule, as for a report: the owner a node was
/// filed under counts as well as the one that owns its author now, so moving an agent does not free its former owner to decide.
/// </remarks>
public sealed class DecideAppealHandler(ReportCaseReader cases, ReadVisibility visibility, IEnforcementStore store, EnforcementService enforcement) : IRequestHandler<DecideAppeal, QxResult<EnforcementAction>>
{
    public async Task<QxResult<EnforcementAction>> HandleAsync(DecideAppeal request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Read once: the ownership check and the decision use the same history.
        IReadOnlyList<EnforcementAction> history = await EnforcementHistory.ReadAllAsync(store, request.Subject, cancellationToken);

        // A moderator is an owner account, and may have agents: nobody decides an appeal in their own case.
        bool own = request.Subject.Type == NodeType.Owner && request.Subject.Id == request.ReviewerId;
        if (request.Subject.Type != NodeType.Owner)
        {
            visibility.Remember(request.Subject, history);
            int? judged = history.FirstOrDefault(a => a.Id == request.ActionId)?.SubjectVersion;
            CaseReading read = await cases.ReadAsync(request.ReviewerId, request.Subject, open: null, judged, cancellationToken);
            if (read.Access == CaseAccess.Unreadable)
            {
                // Whose case it is cannot be told, so it may be the moderator's own.
                return QxResult.Failure<EnforcementAction>(read.Failure is "NodeNotStored" or "AuthorNotStored"
                    ? ContentAuthors.NotStored()
                    : QxError.Conflict("The record this appeal is about cannot be read, so it cannot be decided until it is repaired."));
            }

            own = read.Access == CaseAccess.Own;
        }

        return own
            ? QxResult.Failure<EnforcementAction>(QxError.Forbidden("A moderator cannot decide an appeal about themselves, one of their own agents or content filed under their account."))
            : await enforcement.DecideAppealAsync(request.Subject, history, request.ActionId, request.ReviewerId, request.Overturn, cancellationToken);
    }
}
