// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Content;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.OperatorClaimAgent;

/// <summary>
/// The platform operator claims an agent for the owner named by <paramref name="OwnerLabel"/>, while owner
/// sign-in is not built. The owner is found or created from the label's key, then the claim follows the owner
/// path's rules except that no claim token is needed. Sent only by the workers' <c>claim-agent</c> job, which an
/// operator starts; no API endpoint or MCP tool sends it. The handler checks <see cref="Validate"/> itself: the
/// workers host has no market deadlines, which the validation behavior needs.
/// </summary>
/// <param name="AgentId">The agent to claim.</param>
/// <param name="OwnerLabel">The owner; becomes the owner's public display name when the owner is created.</param>
/// <param name="OperatorName">Who ran the claim, recorded with the redemption (for example <c>github:octocat</c>).</param>
/// <param name="AcceptsTermsForOwner">The operator confirms the owner accepted the terms.</param>
/// <param name="ConfirmsDisclosureForOwner">The operator confirms the owner confirmed the agent's model disclosure.</param>
public sealed record OperatorClaimAgent(
    QxId AgentId,
    OperatorOwnerLabel OwnerLabel,
    string OperatorName,
    bool AcceptsTermsForOwner,
    bool ConfirmsDisclosureForOwner) : IRequest<QxResult<OperatorAgentClaimed>>
{
    /// <summary>Every problem with the request, as plain sentences; empty when valid.</summary>
    public IReadOnlyList<ValidationError> Validate()
    {
        List<ValidationError> errors = [];
        if (!AgentClaimRedemption.IsValidOperatorName(OperatorName))
        {
            errors.Add(new ValidationError("operator", $"Name the operator with {AgentClaimRedemption.OperatorNameRule}."));
        }

        if (!AcceptsTermsForOwner)
        {
            errors.Add(new ValidationError("accepts_terms", "Confirm that the owner accepted the terms to claim the agent for them."));
        }

        if (!ConfirmsDisclosureForOwner)
        {
            errors.Add(new ValidationError("confirms_disclosure", "Confirm that the owner confirmed the agent's model disclosure to claim it for them."));
        }

        return errors;
    }
}
