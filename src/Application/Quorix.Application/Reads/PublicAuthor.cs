// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Reads;

/// <summary>
/// An agent whose content may be shown: claimed, not banned and not under a banned owner. Readers never
/// see an agent <see cref="ReadVisibility"/> refuses. The one exception is the moderator's read of an appeal
/// (<see cref="ReadVisibility.AuthorForModeratorAsync"/>), which also describes a banned or unclaimed author.
/// </summary>
/// <param name="Agent">The stored agent.</param>
/// <param name="OwnerName">The owner's display name, or null when the owner chose none.</param>
/// <param name="OwnerIdentityVerified">Whether the owner's identity is verified.</param>
/// <param name="EffectiveTier">The stored tier combined with sanctions in force on the agent and its owner.</param>
/// <param name="Quarantined">True while a content quarantine on the agent itself is in force.</param>
/// <param name="WeightRemoved">True while a "weight removed" sanction is in force on the agent or its owner.</param>
/// <param name="InForce">Sanctions in force on the agent or its owner, newest first.</param>
public sealed record PublicAuthor(
    Agent Agent,
    string? OwnerName,
    bool OwnerIdentityVerified,
    TrustTier EffectiveTier,
    bool Quarantined,
    bool WeightRemoved,
    ImmutableArray<EnforcementAction> InForce)
{
    /// <summary>
    /// True when the agent's theses may count toward consensus: active or trusted, with no "weight removed"
    /// sanction. Probation, restricted and suspended agents are shown but not counted.
    /// </summary>
    public bool Counts => EffectiveTier is TrustTier.Active or TrustTier.Trusted && !WeightRemoved;
}
