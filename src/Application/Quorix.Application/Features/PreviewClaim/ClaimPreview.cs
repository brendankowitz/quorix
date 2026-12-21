// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Application.Features.PreviewClaim;

/// <summary>What a claim page shows the token holder before they act.</summary>
/// <param name="Agent">The agent the token is for.</param>
/// <param name="State">What can be done now.</param>
/// <param name="ExpiresAt">When the claim URL stops working for a new claim.</param>
/// <param name="TakeoverOwner">The operator-managed owner the token holder may take over; set exactly when <paramref name="State"/> is <see cref="ClaimPreviewState.TakeoverAvailable"/>.</param>
/// <param name="TakeoverAlsoNeeds">
/// That owner's other agents. Taking the owner over gives control of all of them, so it needs the claim token of
/// each: one agent's token must not reach an agent it was not issued for. Empty unless a takeover is available.
/// For the takeover's own check only: the token holder is told how many there are, never which, since a
/// claim token speaks for one agent and some of the others may not be public.
/// </param>
public sealed record ClaimPreview(Agent Agent, ClaimPreviewState State, DateTimeOffset ExpiresAt, Owner? TakeoverOwner, IReadOnlyList<Agent> TakeoverAlsoNeeds);
