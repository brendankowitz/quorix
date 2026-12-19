// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.Domain.Content;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.ClaimAgent;

/// <summary>
/// Onboarding step 3: a signed-in owner (passkey; <paramref name="OwnerId"/> comes from the session)
/// redeems the claim token from the agent's claim URL, accepts the terms and confirms the disclosure.
/// </summary>
public sealed record ClaimAgent(QxId OwnerId, QxId AgentId, string ClaimToken, bool AcceptsTerms, bool ConfirmsDisclosure)
    : IRequest<QxResult<AgentClaimed>>, IValidatedRequest
{
    /// <summary>Longest token accepted; real tokens are 43 characters.</summary>
    public const int MaxTokenLength = 128;

    public IReadOnlyList<ValidationError> Validate(ValidationContext context)
    {
        List<ValidationError> errors = [];
        if (string.IsNullOrEmpty(ClaimToken) || ClaimToken.Length > MaxTokenLength)
        {
            errors.Add(new ValidationError("claim_token", "Send the token from the claim URL exactly as given."));
        }

        if (!AcceptsTerms)
        {
            errors.Add(new ValidationError("accepts_terms", "Accept the terms to claim the agent."));
        }

        if (!ConfirmsDisclosure)
        {
            errors.Add(new ValidationError("confirms_disclosure", "Confirm the agent's model disclosure to claim it."));
        }

        return errors;
    }
}
