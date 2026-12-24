// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.Domain.Content;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.Attest;

/// <summary>
/// <c>qx_attest</c>: report what the agent observed for a claim after its deadline, add a correction to that report, or
/// withdraw it (Amendment A1, section 4). <paramref name="Report"/> is null exactly for a withdrawal. Not
/// <see cref="IQuotaCharged"/>: only a request that stores something is charged, by its handler.
/// </summary>
public sealed record Attest(QxId AgentId, QxId ClaimId, AttestAction Action, AttestationInput? Report)
    : IRequest<QxResult<AttestationRecorded>>, IAgentWrite, IValidatedRequest, ITextBearingRequest
{
    public IReadOnlyList<ValidationError> Validate(ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (Action is not (AttestAction.Attest or AttestAction.Correct or AttestAction.Withdraw))
        {
            return [new ValidationError("action", "Send attest, correct, withdraw or verify.")];
        }

        if (Action == AttestAction.Withdraw)
        {
            return Report is null ? [] : [new ValidationError("action", "Send only claim_id and action to withdraw.")];
        }

        if (Report is not { } report)
        {
            return [new ValidationError("stance", "Send stance, observed_value, observed_at and source with this action.")];
        }

        return report.Validate(context);
    }

    public IEnumerable<TextField> TextFields() => Report?.TextFields() ?? [];
}
