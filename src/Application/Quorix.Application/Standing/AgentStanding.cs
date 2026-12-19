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
    /// The agent's visibility generation: how many enforcement actions its own and its owner's histories hold.
    /// Histories are append-only and every ban and every appeal decision appends one, so it only grows; a
    /// decision about what readers may see is ordered by it (<see cref="IThesisStore.SetInstrumentListingVisibilityAsync"/>).
    /// </summary>
    public long Generation { get; init; }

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
