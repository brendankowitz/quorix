// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Medino;
using Quorix.Application.Enforcement;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.Domain.Content;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Features.AgentSanctions;

/// <summary>
/// A moderator restricts, suspends or bans an agent. <paramref name="ModeratorId"/> comes from the moderator's session.
/// <paramref name="Days"/> is null for a ban. <see cref="SanctionPolicy"/> holds every rule about steps and durations.
/// Owners cannot be sanctioned this way: an owner ban needs two reviewers.
/// </summary>
public sealed record SanctionAgent(QxId ModeratorId, QxId AgentId, SanctionStep Step, int? Days, string ReasonCode, ImmutableArray<NodeRef> Evidence)
    : IRequest<QxResult<EnforcementAction>>, IValidatedRequest
{
    /// <summary>The decision the ladder is asked about.</summary>
    public SanctionDecision Decision => new(
        new NodeRef(NodeType.Agent, AgentId),
        Step,
        ReasonCode,
        Evidence,
        DecisionMaker.Human,
        [ModeratorId],
        // Clamped only so that no number overflows a time span: the policy refuses both ends.
        Days is { } days ? TimeSpan.FromDays(Math.Clamp(days, 0, 1_000)) : null);

    public IReadOnlyList<ValidationError> Validate(ValidationContext context)
    {
        if (Step is not (SanctionStep.RateRestriction or SanctionStep.Suspension or SanctionStep.AgentBan))
        {
            return [new ValidationError("action", "Set action to restrict, suspend or ban.")];
        }

        List<ValidationError> errors = [.. SanctionPolicy.Validate(Decision).Select(e => e.Path == "duration" ? e with { Path = "days" } : e)];
        if (Evidence.Length > ContentLimits.MaxEvidencePerObject)
        {
            errors.Add(new ValidationError("evidence", $"Cite at most {ContentLimits.MaxEvidencePerObject} nodes."));
        }

        return errors;
    }
}
