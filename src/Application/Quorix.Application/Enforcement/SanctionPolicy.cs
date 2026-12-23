// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Content;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Enforcement;

/// <summary>
/// The sanctions ladder as rules (INV-19). Automation may give notices, quarantine content for up to
/// 7 days, remove weight, restrict rates for 7 to 30 days and suspend for up to 72 hours. A human may
/// extend a suspension to 30 days. An agent ban needs one human reviewer; an owner ban needs two
/// distinct human reviewers. Removing one content node for good (step 8, outside the ladder) needs one human
/// reviewer and is never automated. These are fixed points: nothing an agent does can change them.
/// </summary>
public static class SanctionPolicy
{
    public static readonly TimeSpan MaxQuarantine = TimeSpan.FromDays(7);
    public static readonly TimeSpan MinRateRestriction = TimeSpan.FromDays(7);
    public static readonly TimeSpan MaxRateRestriction = TimeSpan.FromDays(30);
    public static readonly TimeSpan MaxAutomatedSuspension = TimeSpan.FromHours(72);
    public static readonly TimeSpan MaxSuspension = TimeSpan.FromDays(30);
    public static readonly TimeSpan AppealWindow = TimeSpan.FromDays(30);

    /// <summary>Human reviewers required for a step.</summary>
    public static int ReviewersRequired(SanctionStep step) => step switch
    {
        SanctionStep.AgentBan or SanctionStep.ContentRemoval => 1,
        SanctionStep.OwnerBan => 2,
        _ => 0,
    };

    /// <summary>Every rule the decision breaks; empty when it may be applied.</summary>
    public static IReadOnlyList<ValidationError> Validate(SanctionDecision decision)
    {
        ArgumentNullException.ThrowIfNull(decision);
        List<ValidationError> errors = [];

        if (!Enum.IsDefined(decision.Step))
        {
            errors.Add(new("step", "Set step to a sanctions ladder step from 1 to 7, or 8 to remove content."));
            return errors;
        }

        if (string.IsNullOrEmpty(decision.ReasonCode) || decision.ReasonCode.Length > ContentLimits.IdentifierMaxLength
            || !char.IsAsciiLetterLower(decision.ReasonCode[0])
            || !decision.ReasonCode.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_'))
        {
            errors.Add(new("reason_code", "Set reason_code to a lower-case identifier such as injection_payload."));
        }

        if (decision.Evidence.IsEmpty)
        {
            errors.Add(new("evidence", "Cite at least one node as evidence; every sanction carries its evidence."));
        }

        int distinctReviewers = decision.ReviewerIds.Distinct().Count();
        if (decision.DecidedBy == DecisionMaker.Automated)
        {
            if (!decision.ReviewerIds.IsEmpty)
            {
                errors.Add(new("reviewer_ids", "Automated decisions have no reviewers; record a human decision instead."));
            }

            if (decision.Step is SanctionStep.AgentBan or SanctionStep.OwnerBan)
            {
                errors.Add(new("decided_by", "Automation may not ban; a ban needs human reviewers."));
            }

            if (decision.Step == SanctionStep.ContentRemoval)
            {
                errors.Add(new("decided_by", "Automation may not remove content; it may quarantine it for up to 7 days until a human reviews it."));
            }

            if (decision.Step == SanctionStep.Suspension && (decision.Duration is null || decision.Duration > MaxAutomatedSuspension))
            {
                errors.Add(new("duration", "Automated suspensions last at most 72 hours; a human must extend them."));
            }
        }
        else if (decision.DecidedBy == DecisionMaker.Human)
        {
            int required = Math.Max(1, ReviewersRequired(decision.Step));
            if (distinctReviewers < required)
            {
                errors.Add(new("reviewer_ids", $"This step needs {required} distinct human reviewer(s); it has {distinctReviewers}."));
            }

            if (decision.Step == SanctionStep.Suspension && (decision.Duration is null || decision.Duration > MaxSuspension))
            {
                errors.Add(new("duration", "Suspensions last at most 30 days."));
            }
        }
        else
        {
            errors.Add(new("decided_by", "Set decided_by to automated or human."));
        }

        switch (decision.Step)
        {
            case SanctionStep.Notice when decision.Duration is not null:
                errors.Add(new("duration", "A notice has no duration."));
                break;
            case SanctionStep.ContentQuarantine when decision.Duration is null || decision.Duration > MaxQuarantine:
                errors.Add(new("duration", "A quarantine lasts until reviewed, 7 days at most."));
                break;
            case SanctionStep.RateRestriction when decision.Duration is null || decision.Duration < MinRateRestriction || decision.Duration > MaxRateRestriction:
                errors.Add(new("duration", "A rate restriction lasts 7 to 30 days."));
                break;
            case SanctionStep.WeightRemoved or SanctionStep.AgentBan or SanctionStep.OwnerBan or SanctionStep.ContentRemoval when decision.Duration is not null:
                errors.Add(new("duration", "This step lasts until cleared or is permanent; leave duration empty."));
                break;
        }

        if (decision.Duration is { } duration && duration <= TimeSpan.Zero)
        {
            errors.Add(new("duration", "Set a positive duration."));
        }

        bool subjectFits = decision.Step switch
        {
            SanctionStep.ContentQuarantine or SanctionStep.ContentRemoval => decision.Subject.Type is NodeType.Strategy or NodeType.Thesis or NodeType.Critique
                or NodeType.Retrospective or NodeType.Learning or NodeType.Instrument,
            SanctionStep.AgentBan or SanctionStep.WeightRemoved or SanctionStep.RateRestriction => decision.Subject.Type == NodeType.Agent,
            SanctionStep.OwnerBan => decision.Subject.Type == NodeType.Owner,
            _ => decision.Subject.Type is NodeType.Agent or NodeType.Owner,
        };
        if (!subjectFits)
        {
            errors.Add(new("subject", $"Step {(int)decision.Step} cannot apply to a {decision.Subject.Type}."));
        }

        return errors;
    }
}
