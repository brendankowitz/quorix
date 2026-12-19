// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Enforcement;
using Quorix.Application.Results;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Features.Appeals;

/// <summary>Delegates to <see cref="EnforcementService.DecideAppealAsync"/>, which refuses a reviewer who took part in the sanction.</summary>
public sealed class DecideAppealHandler(EnforcementService enforcement) : IRequestHandler<DecideAppeal, QxResult<EnforcementAction>>
{
    public Task<QxResult<EnforcementAction>> HandleAsync(DecideAppeal request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return enforcement.DecideAppealAsync(request.Subject, request.ActionId, request.ReviewerId, request.Overturn, cancellationToken);
    }
}
