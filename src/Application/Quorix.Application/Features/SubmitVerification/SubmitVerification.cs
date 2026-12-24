// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Features.Attest;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.Domain.Content;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.SubmitVerification;

/// <summary>
/// <c>qx_attest</c> with <c>action: "verify"</c>: a trusted verifier's report on a claim assigned to it (Amendment A1,
/// section 5.3). It costs no quota: a verifier can send one report for each task, and has a bounded number of tasks.
/// </summary>
public sealed record SubmitVerification(QxId AgentId, QxId ClaimId, AttestationInput? Report)
    : IRequest<QxResult<VerificationRecorded>>, IAgentWrite, IVerifierMaySend, IValidatedRequest, ITextBearingRequest
{
    public IReadOnlyList<ValidationError> Validate(ValidationContext context) =>
        Report is { } report
            ? report.Validate(context)
            : [new ValidationError("stance", "Send stance, observed_value, observed_at and source with this action.")];

    public IEnumerable<TextField> TextFields() => Report?.TextFields() ?? [];
}
