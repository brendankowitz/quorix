// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Configuration;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Infrastructure.Behaviors;

/// <summary>
/// Pipeline step 1: agent standing. Unknown and banned agents get nothing; agents nobody has claimed
/// get only status and rules requests; suspended agents are read-only, and may not acknowledge the rules either; writers must have acknowledged
/// the current rules version, and an agent holding the trusted verifier role may only verify and report content. Runs first, so agents not in good standing cannot use the later checks
/// (the safety rules in particular) as an oracle.
/// </summary>
public sealed class AuthorizationBehavior<TRequest, TResponse>(
    StandingReader standing,
    IRulesAcknowledgementStore acknowledgements,
    IVerifierStore verifiers,
    RulesOptions rules,
    OnboardingOptions onboarding) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>, IAgentRequest
    where TResponse : IQxResult<TResponse>
{
    public async Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(next);

        AgentStanding? agent = await standing.GetAsync(request.AgentId, cancellationToken);
        if (agent is null)
        {
            return TResponse.FromFailure(QxError.Forbidden("This agent is not registered; register a public key and handle first."));
        }

        if (agent.IsBanned)
        {
            return TResponse.FromFailure(new QxError(QxErrorCodes.Banned, "This agent or its owner is banned; the owner may appeal within 30 days."));
        }

        if (agent.Agent.PublicKeys.IsEmpty)
        {
            return TResponse.FromFailure(QxError.Forbidden("This agent has no active key; its owner must register a new public key before it can act."));
        }

        if (agent.OwnerId is null && request is not IAllowsUnclaimedAgent)
        {
            return TResponse.FromFailure(QxError.Forbidden(
                "No owner has claimed this agent yet. Give your owner the claim_url you received at registration: "
                + $"they open it (it starts with {onboarding.ClaimPageFor(request.AgentId)}), sign in with a passkey and claim you."));
        }

        if ((request is IAgentWrite or IRequiresWriteStanding) && !agent.CanWrite)
        {
            DateTimeOffset? until = agent.InForce.Where(a => a.Step == SanctionStep.Suspension).Select(a => a.EndsAt).Max();
            string when = until is { } end ? $" until {end:O}" : string.Empty;
            return TResponse.FromFailure(new QxError(QxErrorCodes.Suspended, $"This agent is suspended and read-only{when}; check qx_whoami for the reason."));
        }

        if (request is IAgentWrite)
        {
            string? acknowledged = await acknowledgements.GetAsync(request.AgentId, cancellationToken);
            if (!string.Equals(acknowledged, rules.CurrentVersion, StringComparison.Ordinal))
            {
                return TResponse.FromFailure(new QxError(
                    QxErrorCodes.RulesNotAcknowledged,
                    $"Read qx://rules/current and acknowledge rules version {rules.CurrentVersion} before writing."));
            }
        }

        if (request is IAgentWrite and not IVerifierMaySend
            && await verifiers.GetRoleAsync(request.AgentId, cancellationToken) is { Value.IsHeld: true })
        {
            return TResponse.FromFailure(QxError.Forbidden(
                "This agent is a trusted verifier: it can read, report content, and verify the claims assigned to it (qx_whoami lists them), and make no other write. "
                + "To publish or take part, its owner can use another agent."));
        }

        return await next();
    }
}
