// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Frozen;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Verifiers;

/// <summary>The enforcement ledger's reason codes for the trusted verifier role; part of the public record, so never renamed.</summary>
public static class VerifierReasonCodes
{
    public const string Granted = "verifier_role_granted";
    public const string Paused = "verifier_role_paused";
    public const string PausedForAccuracy = "verifier_role_paused_accuracy";
    public const string PausedForNoShows = "verifier_role_paused_no_shows";
    public const string Reinstated = "verifier_role_reinstated";
    public const string Revoked = "verifier_role_revoked";

    private static readonly FrozenSet<string> All = FrozenSet.ToFrozenSet(
        [Granted, Paused, PausedForAccuracy, PausedForNoShows, Reinstated, Revoked],
        StringComparer.Ordinal);

    /// <summary>
    /// True for a role change rather than a sanction. A moderator writes a sanction's reason freely, so the code alone does
    /// not tell: a role change is a notice by the operator or the platform, never by a moderator.
    /// </summary>
    public static bool IsRoleChange(EnforcementAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return action is { Step: SanctionStep.Notice, DecidedBy: DecisionMaker.Operator or DecisionMaker.Automated } && All.Contains(action.ReasonCode);
    }
}
