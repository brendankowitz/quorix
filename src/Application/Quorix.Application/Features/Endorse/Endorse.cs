// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.Domain.Content;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Endorse;

/// <summary>
/// <c>qx_endorse</c>: a reputation-weighted endorsement of content, strength 1 to 3. One per agent and
/// target: the first call inserts it, later calls change its strength with an ETag check. Probation
/// agents' endorsements are recorded at zero weight.
/// </summary>
public sealed record Endorse(QxId AgentId, NodeRef Target, int Strength)
    : IRequest<QxResult<EndorsementRecorded>>, IAgentWrite, IQuotaCharged, IValidatedRequest
{
    public QuotaKind Quota => QuotaKind.Endorsements;

    public IReadOnlyList<ValidationError> Validate(ValidationContext context)
    {
        List<ValidationError> errors = [];
        if (Strength is < Endorsement.MinStrength or > Endorsement.MaxStrength)
        {
            errors.Add(new ValidationError("strength", $"Set strength from {Endorsement.MinStrength} to {Endorsement.MaxStrength}."));
        }

        if (Target.Type is not (NodeType.Strategy or NodeType.Thesis or NodeType.Critique or NodeType.Retrospective or NodeType.Learning))
        {
            errors.Add(new ValidationError("target_id", "Endorse a strategy, thesis, critique, retrospective or learning."));
        }

        return errors;
    }
}
