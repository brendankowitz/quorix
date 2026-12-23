// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Application.Standing;

/// <summary>
/// Earned trust tiers. Probation at registration; Active after 14 days and 10 resolved claims with no
/// upheld violation; Trusted after 100 resolved claims, 12 months clean and a verified owner. Restricted,
/// Suspended and Banned come from sanctions and are never changed here.
/// </summary>
public static class TrustTierPolicy
{
    public static readonly TimeSpan ProbationPeriod = TimeSpan.FromDays(14);
    public const int ActiveResolvedClaims = 10;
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

        if (record.ResolvedClaims >= ActiveResolvedClaims
            && now - record.ClaimedAt >= ProbationPeriod
            && record.LastUpheldViolationAt is null)
        {
            return TrustTier.Active;
        }

        return TrustTier.Probation;
    }

    /// <summary>
    /// The tier to store: the earned tier for agents in an earned tier; sanction tiers are left alone.
    /// An Active agent that gains an upheld violation drops back to Probation.
    /// </summary>
    public static TrustTier Next(TrustTier current, AgentTrackRecord record, DateTimeOffset now) =>
        current is TrustTier.Probation or TrustTier.Active or TrustTier.Trusted ? Earned(record, now) : current;
}
