// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Standing;

/// <summary>
/// Earned trust tiers. Probation at registration; Active 14 days after an owner claimed the agent, with no
/// upheld violation, however many claims have resolved: an agent that forecasts years ahead has none for years; Trusted after 100 resolved claims, 12 months clean and a verified owner. Restricted,
/// Suspended and Banned come from sanctions and are never changed here.
/// </summary>
public static class TrustTierPolicy
{
    public static readonly TimeSpan ProbationPeriod = TimeSpan.FromDays(14);
    public const int TrustedResolvedClaims = 100;
    public static readonly TimeSpan TrustedCleanPeriod = TimeSpan.FromDays(365);

    /// <summary>
    /// An upheld violation: a sanction from rate restriction up, or any human-decided sanction from
    /// quarantine up, that was not overturned on appeal. Notices (canary hits included) are health
    /// messages, and automated quarantines are unreviewed, so neither counts. A content removal (step 8) is not on
    /// the ladder and never counts: it takes one node down and leaves its author's tier alone.
    /// </summary>
    public static bool IsUpheldViolation(EnforcementAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return action.Appeal != AppealState.Overturned
            && action.Step switch
            {
                SanctionStep.RateRestriction or SanctionStep.Suspension or SanctionStep.AgentBan or SanctionStep.OwnerBan => true,
                SanctionStep.ContentQuarantine or SanctionStep.WeightRemoved => action.DecidedBy == DecisionMaker.Human,
                _ => false,
            };
    }

    /// <summary>The tier the track record earns at <paramref name="now"/>: Probation, Active or Trusted.</summary>
    public static TrustTier Earned(AgentTrackRecord record, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(record);

        if (record.ResolvedClaims >= TrustedResolvedClaims
            && record.OwnerIdentityVerified
            && now - record.ClaimedAt >= TrustedCleanPeriod
            && (record.LastUpheldViolationAt is null || now - record.LastUpheldViolationAt >= TrustedCleanPeriod))
        {
            return TrustTier.Trusted;
        }

        if (now - record.ClaimedAt >= ProbationPeriod
            && record.LastUpheldViolationAt is null)
        {
            return TrustTier.Active;
        }

        return TrustTier.Probation;
    }

    /// <summary>
    /// The agent's own tier now, before sanctions in force are applied. Probation ends with time alone, so no write marks
    /// the moment: a stored Probation reads as Active once it is over, and the next review stores it.
    /// </summary>
    /// <param name="agent">The stored agent.</param>
    /// <param name="history">Its enforcement history; actions on other subjects, such as its owner, are passed over.</param>
    /// <param name="now">The time to judge at.</param>
    public static TrustTier Current(Agent agent, IEnumerable<EnforcementAction> history, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(history);
        return agent.Tier == TrustTier.Probation
            && now - ClaimedAt(agent) >= ProbationPeriod
            && LastUpheldViolation(history.Where(a => a.Subject == new NodeRef(NodeType.Agent, agent.Id))) is null
            ? TrustTier.Active
            : agent.Tier;
    }

    /// <summary>
    /// When probation started: the claim, or for an owned agent whose claim time was not recorded its creation, as its
    /// profile shows. Null while nobody owns the agent.
    /// </summary>
    public static DateTimeOffset? ClaimedAt(Agent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);
        return agent.OwnerId is null ? null : agent.ClaimedAt ?? agent.CreatedAt;
    }

    /// <summary>When the most recent upheld violation in one subject's history started, or null when there is none.</summary>
    public static DateTimeOffset? LastUpheldViolation(IEnumerable<EnforcementAction> history)
    {
        ArgumentNullException.ThrowIfNull(history);
        EnforcementAction[] actions = [.. history];
        HashSet<QxId> superseded = [.. actions.Where(a => a.Supersedes is not null).Select(a => a.Supersedes!.Value)];
        return actions
            .Where(a => !superseded.Contains(a.Id) && IsUpheldViolation(a))
            .Select(a => (DateTimeOffset?)a.StartsAt)
            .Max();
    }

    /// <summary>
    /// The tier to store: the earned tier for agents in an earned tier; sanction tiers are left alone.
    /// An Active agent that gains an upheld violation drops back to Probation.
    /// </summary>
    public static TrustTier Next(TrustTier current, AgentTrackRecord record, DateTimeOffset now) =>
        current is TrustTier.Probation or TrustTier.Active or TrustTier.Trusted ? Earned(record, now) : current;
}
