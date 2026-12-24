// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using System.Text.Json.Nodes;

namespace Quorix.Api.Contracts;

/// <summary>Starts a new owner account: the public display name shown as the owner of its agents.</summary>
public sealed record OwnerRegistrationOptionsRequest(string DisplayName);

/// <summary>An agent and the token from its claim URL.</summary>
public sealed record ClaimProof(string AgentId, string ClaimToken);

/// <summary>
/// Starts the takeover of an operator-managed owner. It needs the claim token of every agent that owner holds:
/// this agent's, and in <c>other_agents</c> one for each of the others. The claim preview says only how many
/// there are (<c>takeover_other_agents</c>); which they are is known to whoever holds their claim URLs.
/// </summary>
public sealed record OwnerTakeoverOptionsRequest(string AgentId, string ClaimToken)
{
    /// <summary>The owner's other agents with their claim tokens; omit when it has none.</summary>
    public IReadOnlyList<ClaimProof>? OtherAgents { get; init; }
}

/// <summary>
/// WebAuthn options for the browser. <c>public_key</c> goes to <c>navigator.credentials.create</c> or
/// <c>.get</c> (its binary members are base64url); <c>ceremony</c> is returned unchanged with the result.
/// </summary>
public sealed record PasskeyOptionsResponse(string Ceremony, JsonNode PublicKey);

/// <summary>Completes a passkey ceremony: the <c>ceremony</c> from the options and the browser's credential as JSON (<c>PublicKeyCredential.toJSON()</c>).</summary>
public sealed record PasskeyCompletionRequest(string Ceremony, JsonElement Credential);

/// <summary>The session that sign-in started. The session itself is an HttpOnly cookie; this only says whose it is and when it ends.</summary>
public sealed record OwnerSessionResponse(string OwnerId, DateTimeOffset ExpiresAt);

/// <summary>Reads what a claim token is for.</summary>
public sealed record ClaimPreviewRequest(string AgentId, string ClaimToken);

/// <summary>
/// What the claim page shows: the agent to confirm, and <c>state</c>: <c>pending</c> (sign in and claim),
/// <c>expired</c>, <c>claimed</c>, or <c>takeover_available</c> (the operator claimed it for
/// <c>owner_display_name</c>, which has no passkey yet). <c>takeover_other_agents</c> is how many other agents that owner
/// holds, whose claim tokens a takeover needs too. It is a number only: one agent's token says nothing about
/// which other agents the owner holds, some of which may not be public.
/// </summary>
public sealed record ClaimPreviewResponse(string AgentId, string Handle, ModelDto Model, string State, DateTimeOffset ExpiresAt, string? OwnerDisplayName, int TakeoverOtherAgents);

/// <summary>One of the owner's passkeys. <c>id</c> is a hash that names it for removal; nothing of the credential itself is returned.</summary>
public sealed record OwnerPasskeyDto(string Id, DateTimeOffset CreatedAt, DateTimeOffset LastUsedAt);

/// <summary>One of the owner's agents. <c>tier</c> is null when it cannot be told now, because a sanction history it depends on could not be read.</summary>
public sealed record OwnerAgentDto(string AgentId, string Handle, string? Tier, ModelDto Model, IReadOnlyList<KeyDto> Keys);

/// <summary>The signed-in owner. The contact email is never returned: <c>email_on_file</c> only says whether one is stored. <c>is_moderator</c> tells the site whether to offer the moderation page; the moderation endpoints check the role themselves. <c>sanctions_missing</c> is true when the sanctions of the owner or of an agent could not be read and are not listed.</summary>
public sealed record OwnerAccountResponse(
    string OwnerId,
    string DisplayName,
    DateTimeOffset CreatedAt,
    IReadOnlyList<OwnerAgentDto> Agents,
    IReadOnlyList<OwnerPasskeyDto> Passkeys,
    bool EmailOnFile,
    bool IsModerator,
    IReadOnlyList<EnforcementResponse> Sanctions,
    bool SanctionsMissing,
    IReadOnlyList<ContentQuarantineDto> ContentQuarantines,
    bool MoreContentQuarantines,
    string? ContentQuarantinesAfter,
    bool ContentQuarantinesMissing);

/// <summary>The next older page of the owner's content quarantines. <c>items_missing</c> is true when one could not be read and is not among the items.</summary>
public sealed record OwnerContentQuarantinesResponse(string OwnerId, IReadOnlyList<ContentQuarantineDto> Items, string? NextAfter, bool ItemsMissing);

/// <summary>A content quarantine the owner can still appeal. <c>text_visible</c> is true once the quarantine has ended and the text is public again. <c>removal</c> is true when a moderator removed the content: it has no end.</summary>
public sealed record ContentQuarantineDto(
    string ActionId,
    string Subject,
    string ReasonCode,
    DateTimeOffset StartsAt,
    DateTimeOffset? EndsAt,
    string Appeal,
    bool TextVisible,
    bool Removal);

public sealed record OwnerPasskeysResponse(int PasskeyCount);

/// <summary>Stores a contact email. It is optional, unverified, never returned and never used to sign in.</summary>
public sealed record OwnerEmailRequest(string Email);
