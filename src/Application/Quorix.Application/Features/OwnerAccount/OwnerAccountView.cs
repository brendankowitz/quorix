// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.OwnerAccount;

/// <summary>What an owner sees of itself.</summary>
/// <param name="Owner">The owner record.</param>
/// <param name="Agents">Its agents, oldest first, each with its tier now.</param>
/// <param name="Sanctions">Every sanction recorded against the owner or one of its agents, newest first, so the owner can appeal by ID.</param>
/// <param name="SanctionsMissing">True when the history of the owner or of an agent could not be read, so its sanctions are not on the list.</param>
/// <param name="IsModerator">Whether the owner may act as a moderator now (see <see cref="Moderators.ModeratorRole"/>); false when the owner's own history could not be read.</param>
/// <param name="ContentQuarantines">Content quarantines from the last 30 days, including ones already appealed, newest first, at most <see cref="GetOwnerAccountHandler.MaxContentQuarantines"/>.</param>
/// <param name="MoreContentQuarantines">True when further content quarantines in that window were left off the list.</param>
/// <param name="ContentQuarantinesAfter">The cursor for the next page when a further page remains; otherwise null.</param>
/// <param name="ContentQuarantinesMissing">True when a content quarantine could not be read and is not on the list.</param>
public sealed record OwnerAccountView(
    Owner Owner,
    ImmutableArray<OwnedAgent> Agents,
    ImmutableArray<EnforcementAction> Sanctions,
    bool SanctionsMissing,
    bool IsModerator,
    ImmutableArray<ContentQuarantineListing> ContentQuarantines,
    bool MoreContentQuarantines,
    ContentQuarantineCursor? ContentQuarantinesAfter,
    bool ContentQuarantinesMissing);

/// <summary>One of the owner's agents.</summary>
/// <param name="Agent">The stored agent.</param>
/// <param name="Tier">Its tier now, sanctions in force included, as its own page shows it; null when its history or its owner's could not be read.</param>
public sealed record OwnedAgent(Agent Agent, TrustTier? Tier);
