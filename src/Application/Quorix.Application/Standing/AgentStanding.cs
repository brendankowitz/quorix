// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Standing;

/// <summary>An agent as the pipeline sees it: the stored record, its effective tier and the sanctions in force.</summary>
/// <param name="Agent">The stored agent.</param>
/// <param name="Version">The agent's concurrency token.</param>
/// <param name="EffectiveTier">The stored tier combined with sanctions in force on the agent and its owner.</param>
/// <param name="InForce">Sanctions in force on the agent or its owner, newest first.</param>
public sealed record AgentStanding(Agent Agent, VersionToken Version, TrustTier EffectiveTier, ImmutableArray<EnforcementAction> InForce)
{
    /// <summary>
    /// The agent's visibility generation, which orders decisions about what readers may see
    /// (<see cref="IThesisStore.SetInstrumentListingVisibilityAsync"/>). It encodes every input of
    /// <see cref="Reads.ReadVisibility.IsHiddenAuthor"/> so that it only grows and one generation read in one
    /// snapshot means one decision: <c>2^40 × owner changes + 4 × actions + 2 × bound + settled</c>, where
    /// <c>owner changes</c> is <see cref="Agent.OwnerChanges"/> (it leads, so a decision read under a new owner is
    /// later than every decision read under an earlier one, even when the new owner's enforcement history is
    /// shorter), <c>actions</c> counts the agent's and its owner's enforcement histories (append-only; every ban and
    /// appeal decision appends one), <c>bound</c> is 1 once the agent has an owner, and <c>settled</c> is 1
    /// when the stored tier agrees with the bans in force (it is 0 while a ban's tier change or an overturn's tier
    /// restore is still owed). Bans have no end time, so time does not change the decision. Within one action it
    /// goes from unsettled to settled; the one way back is a ban's late tier write after an overturn, which that
    /// write itself corrects, and a decision read meanwhile is refused as older than the settled one already
    /// applied. Two reads whose agent and owner histories were taken at different moments can reach the same total
    /// with different decisions; the store applies the first and refuses the other, and each reconciliation reads
    /// the standing again after its write, which then gives a higher generation.
    /// </summary>
    public long Generation { get; init; }

    /// <summary>Owner changes are shifted past any count of enforcement actions one agent and its owner can reach.</summary>
    private const int OwnerChangeShift = 40;

    /// <summary>The generation of a standing with these inputs (see <see cref="Generation"/>).</summary>
    public static long GenerationOf(long ownerChanges, int actions, bool bound, bool settled) =>
        (ownerChanges << OwnerChangeShift) + (4L * actions) + (bound ? 2 : 0) + (settled ? 1 : 0);

    /// <summary>The owner, or null before an owner claims the agent.</summary>
    public QxId? OwnerId => Agent.OwnerId;

    /// <summary>Banned agents (or agents of banned owners) can do nothing.</summary>
    public bool IsBanned => EffectiveTier == TrustTier.Banned;

    /// <summary>Suspended agents are read-only.</summary>
    public bool CanWrite => EffectiveTier is TrustTier.Probation or TrustTier.Active or TrustTier.Trusted or TrustTier.Restricted;

    /// <summary>
    /// False for probation and restricted agents and while a "weight removed" sanction is in force:
    /// their endorsements and votes are recorded but count for nothing (INV-14).
    /// </summary>
    public bool HasEndorsementWeight =>
        EffectiveTier is TrustTier.Active or TrustTier.Trusted && !InForce.Any(a => a.Step == SanctionStep.WeightRemoved);

    /// <summary>The tier that decides quotas: restricted agents get probation limits.</summary>
    public TrustTier QuotaTier => EffectiveTier == TrustTier.Restricted ? TrustTier.Probation : EffectiveTier;
}
