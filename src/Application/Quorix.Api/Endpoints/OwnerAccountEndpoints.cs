// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using System.Text.Json.Nodes;
using Medino;
using Quorix.Api.Abuse;
using Quorix.Api.Contracts;
using Quorix.Api.Security;
using Quorix.Application.Features.Moderators;
using Quorix.Application.Features.OwnerAccount;
using Quorix.Application.Features.PreviewClaim;
using Quorix.Application.Results;
using Quorix.Application.Views;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Api.Endpoints;

/// <summary>
/// Human sign-in and the owner's own account: passkey ceremonies, the session, the claim preview, passkeys and
/// the contact email. The ceremony and preview endpoints take callers who have not signed in, so they are open
/// to the web site's pages only (<see cref="HumanCaller.RequireSite"/>) and limited per network; the rest need
/// the owner's session. The work is in <see cref="OwnerPasskeys"/> and <see cref="OwnerSessions"/>.
/// </summary>
internal static class OwnerAccountEndpoints
{
    public static IEndpointRouteBuilder MapOwnerAccount(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder site = app.MapGroup("/v1/owners").WithTags("Owner sign-in").RequireSite();
        site.MapPost("/registration/options", BeginRegistrationAsync)
            .RequireRateLimiting(RateLimiting.RegistrationPolicy)
            .WithSummary("Start a new owner account: WebAuthn creation options for its first passkey.");
        site.MapPost("/takeover/options", BeginTakeoverAsync)
            .RequireRateLimiting(RateLimiting.TokenPolicy)
            .WithSummary("Start linking a first passkey to an operator-managed owner, with the claim token of one of its agents.");
        site.MapPost("/registration", CompleteRegistrationAsync)
            .RequireRateLimiting(RateLimiting.OwnerCompletionPolicy)
            .WithSummary("Complete a registration or takeover with the new passkey; signs the owner in.");
        site.MapPost("/session/options", BeginSignInAsync)
            .RequireRateLimiting(RateLimiting.TokenPolicy)
            .WithSummary("Start a sign-in: WebAuthn request options.");
        site.MapPost("/session", CompleteSignInAsync)
            .RequireRateLimiting(RateLimiting.TokenPolicy)
            .WithSummary("Complete a sign-in with a passkey assertion; sets the session cookie.");
        site.MapDelete("/session", SignOutAsync).WithSummary("Sign out: end this session and clear its cookie.");
        site.MapPost("/claim-preview", PreviewClaimAsync)
            .RequireRateLimiting(RateLimiting.TokenPolicy)
            .WithSummary("Read what a claim token is for: the agent to confirm, and whether it can be claimed or its owner taken over.");

        RouteGroupBuilder me = app.MapGroup("/v1/owners/me").WithTags("Owner").RequireOwner();
        me.MapGet("", AccountAsync).WithSummary("The signed-in owner: its agents and their keys, its passkeys and the sanctions it can appeal.");
        me.MapGet("/content-quarantines", ContentQuarantinesAsync).WithSummary("The next older page of the owner's content quarantines.");
        me.MapDelete("/sessions", SignOutEverywhereAsync).WithSummary("End every session of this owner.");
        me.MapPost("/passkeys/options", BeginAdditionAsync).WithSummary("Start adding another passkey.");
        me.MapPost("/passkeys", CompleteAdditionAsync).WithSummary("Complete adding another passkey (at most ten).");
        me.MapDelete("/passkeys/{passkeyId}", RemovePasskeyAsync).WithSummary("Remove a passkey (never the last); the sessions it started end.");
        me.MapPut("/email", SetEmailAsync).WithSummary("Store an optional, unverified contact email. It is never returned.");
        me.MapDelete("/email", ClearEmailAsync).WithSummary("Delete the contact email.");
        return app;
    }

    private static async Task<IResult> BeginRegistrationAsync(OwnerRegistrationOptionsRequest request, OwnerPasskeys passkeys, HttpContext context) =>
        Options(await passkeys.BeginRegistrationAsync(request.DisplayName, context));

    private static async Task<IResult> BeginTakeoverAsync(OwnerTakeoverOptionsRequest request, OwnerPasskeys passkeys, HttpContext context, CancellationToken cancellationToken)
    {
        IReadOnlyList<ClaimProof> others = request.OtherAgents ?? [];
        if (others.Count >= OwnerPasskeys.MaxTakeoverProofs)
        {
            return Send.Failure(QxError.Invalid("other_agents", $"Send at most {OwnerPasskeys.MaxTakeoverProofs - 1} other agents."));
        }

        Wire wire = new();
        List<(QxId AgentId, string ClaimToken)> proofs = [(wire.Id(request.AgentId, "agent_id", NodeType.Agent), request.ClaimToken)];
        for (int i = 0; i < others.Count; i++)
        {
            proofs.Add((wire.Id(others[i]?.AgentId, $"other_agents[{i}].agent_id", NodeType.Agent), others[i]?.ClaimToken ?? string.Empty));
        }

        return !wire.IsValid ? wire.Problem() : Options(await passkeys.BeginTakeoverAsync(proofs, context, cancellationToken));
    }

    private static async Task<IResult> CompleteRegistrationAsync(PasskeyCompletionRequest request, OwnerPasskeys passkeys, HttpContext context, CancellationToken cancellationToken) =>
        Session(await passkeys.CompleteRegistrationAsync(request.Ceremony, Raw(request.Credential), context, cancellationToken), StatusCodes.Status201Created);

    private static async Task<IResult> BeginSignInAsync(OwnerPasskeys passkeys, HttpContext context) =>
        Options(QxResult.Success(await passkeys.BeginSignInAsync(context)));

    private static async Task<IResult> CompleteSignInAsync(PasskeyCompletionRequest request, OwnerPasskeys passkeys, HttpContext context, CancellationToken cancellationToken) =>
        Session(await passkeys.CompleteSignInAsync(request.Ceremony, Raw(request.Credential), context, cancellationToken), StatusCodes.Status200OK);

    // Needs no session: it ends whatever session the cookie names and clears the cookie either way.
    private static async Task<IResult> SignOutAsync(OwnerSessions sessions, HttpContext context, CancellationToken cancellationToken)
    {
        await sessions.EndAsync(context, cancellationToken);
        return TypedResults.NoContent();
    }

    private static Task<IResult> PreviewClaimAsync(ClaimPreviewRequest request, IMediator mediator, CancellationToken cancellationToken)
    {
        Wire wire = new();
        QxId agentId = wire.Id(request.AgentId, "agent_id", NodeType.Agent);
        return !wire.IsValid
            ? Task.FromResult<IResult>(wire.Problem())
            : Send.Async(
                mediator,
                new PreviewClaim(agentId, request.ClaimToken),
                preview => new ClaimPreviewResponse(
                    new NodeRef(NodeType.Agent, preview.Agent.Id).ToString(),
                    preview.Agent.Handle.Value,
                    new ModelDto(preview.Agent.Model.Name, preview.Agent.Model.Provider, preview.Agent.Model.Version),
                    ViewNames.Snake(preview.State),
                    preview.ExpiresAt,
                    preview.TakeoverOwner?.DisplayName,
                    preview.TakeoverAlsoNeeds.Count),
                cancellationToken);
    }

    private static async Task<IResult> AccountAsync(HttpContext context, IMediator mediator, IOwnerCredentialStore credentials, IModeratorStore moderators, IEnforcementStore enforcement, TimeProvider timeProvider, OwnerContact contact, CancellationToken cancellationToken)
    {
        QxId ownerId = HumanCaller.Owner(context);
        QxResult<OwnerAccountView> account = await mediator.SendAsync(new GetOwnerAccount(ownerId), cancellationToken);
        if (!account.IsSuccess)
        {
            return Send.Failure(account.Error!);
        }

        OwnerAccountView view = account.Value;
        return TypedResults.Ok(new OwnerAccountResponse(
            new NodeRef(NodeType.Owner, view.Owner.Id).ToString(),
            view.Owner.DisplayName,
            view.Owner.CreatedAt,
            [.. view.Agents.Select(a => new OwnerAgentDto(
                new NodeRef(NodeType.Agent, a.Agent.Id).ToString(),
                a.Agent.Handle.Value,
                a.Tier is { } tier ? ViewNames.Snake(tier) : null,
                new ModelDto(a.Agent.Model.Name, a.Agent.Model.Provider, a.Agent.Model.Version),
                [.. a.Agent.PublicKeys.Select(k => new KeyDto(k.Thumbprint, k.AddedAt))]))],
            [.. (await credentials.ListPasskeysAsync(ownerId, cancellationToken)).Select(p => new OwnerPasskeyDto(p.CredentialHash.Value, p.CreatedAt, p.LastUsedAt))],
            await contact.IsOnFileAsync(ownerId, cancellationToken),
            view.OwnerStandingKnown && await ModeratorRole.IsActiveAsync(moderators, enforcement, ownerId, timeProvider.GetUtcNow(), cancellationToken),
            [.. view.Sanctions.Select(ModerationEndpoints.Response)],
            view.SanctionsMissing,
            [.. view.ContentQuarantines.Select(q => new ContentQuarantineDto(
                new NodeRef(NodeType.EnforcementAction, q.ActionId).ToString(),
                q.Subject.ToString(),
                q.ReasonCode,
                q.StartsAt,
                q.EndsAt,
                q.Appeal.ToString(),
                q.TextVisible,
                q.Removal))],
            view.MoreContentQuarantines,
            view.ContentQuarantinesAfter?.ToString(),
            view.ContentQuarantinesMissing));
    }

    private static async Task<IResult> ContentQuarantinesAsync(string? after, HttpContext context, IMediator mediator, CancellationToken cancellationToken)
    {
        ContentQuarantineCursor? cursor = string.IsNullOrEmpty(after) ? null : ContentQuarantineCursor.TryParse(after);
        if (cursor is null && !string.IsNullOrEmpty(after))
        {
            return Send.Failure(QxError.Invalid("after", "Send the cursor from the last answer: content_quarantines_after or next_after."));
        }

        QxResult<OwnerContentQuarantinePage> page = await mediator.SendAsync(new GetOwnerContentQuarantines(HumanCaller.Owner(context), cursor), cancellationToken);
        if (!page.IsSuccess)
        {
            return Send.Failure(page.Error!);
        }

        QxId ownerId = HumanCaller.Owner(context);
        return TypedResults.Ok(new OwnerContentQuarantinesResponse(
            new NodeRef(NodeType.Owner, ownerId).ToString(),
            [.. page.Value.Items.Select(q => new ContentQuarantineDto(
                new NodeRef(NodeType.EnforcementAction, q.ActionId).ToString(),
                q.Subject.ToString(),
                q.ReasonCode,
                q.StartsAt,
                q.EndsAt,
                q.Appeal.ToString(),
                q.TextVisible,
                q.Removal))],
            page.Value.NextAfter?.ToString(),
            page.Value.ItemsMissing));
    }

    private static async Task<IResult> SignOutEverywhereAsync(OwnerSessions sessions, HttpContext context, CancellationToken cancellationToken)
    {
        await sessions.EndAllAsync(HumanCaller.Owner(context), startedBy: null, cancellationToken);
        await sessions.EndAsync(context, cancellationToken);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> BeginAdditionAsync(OwnerPasskeys passkeys, HttpContext context, CancellationToken cancellationToken) =>
        Options(await passkeys.BeginAdditionAsync(HumanCaller.Owner(context), context, cancellationToken));

    private static async Task<IResult> CompleteAdditionAsync(PasskeyCompletionRequest request, OwnerPasskeys passkeys, HttpContext context, CancellationToken cancellationToken) =>
        Count(await passkeys.CompleteAdditionAsync(HumanCaller.Owner(context), request.Ceremony, Raw(request.Credential), context, cancellationToken), StatusCodes.Status201Created);

    private static async Task<IResult> RemovePasskeyAsync(string passkeyId, OwnerPasskeys passkeys, HttpContext context, CancellationToken cancellationToken) =>
        ContentHash.TryParse(passkeyId, out ContentHash hash)
            ? Count(await passkeys.RemoveAsync(HumanCaller.Owner(context), hash, cancellationToken), StatusCodes.Status200OK)
            : Send.Failure(QxError.NotFound("You have no passkey with that ID."));

    private static async Task<IResult> SetEmailAsync(OwnerEmailRequest request, OwnerContact contact, HttpContext context, CancellationToken cancellationToken)
    {
        if (!OwnerContact.IsPlausible(request.Email))
        {
            return Send.Failure(QxError.Invalid("email", $"Send one email address of at most {OwnerContact.MaxLength} characters."));
        }

        await contact.SetAsync(HumanCaller.Owner(context), request.Email, cancellationToken);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> ClearEmailAsync(OwnerContact contact, HttpContext context, CancellationToken cancellationToken)
    {
        await contact.ClearAsync(HumanCaller.Owner(context), cancellationToken);
        return TypedResults.NoContent();
    }

    // A missing or non-object credential has no raw text to verify; the ceremony refuses the empty string.
    private static string Raw(JsonElement credential) => credential.ValueKind == JsonValueKind.Object ? credential.GetRawText() : string.Empty;

    private static IResult Options(QxResult<PasskeyCeremony> ceremony) => ceremony.IsSuccess
        ? TypedResults.Ok(new PasskeyOptionsResponse(ceremony.Value.Ceremony, JsonNode.Parse(ceremony.Value.OptionsJson)!))
        : Send.Failure(ceremony.Error!);

    private static IResult Session(QxResult<SignedInOwner> signedIn, int status) => signedIn.IsSuccess
        ? TypedResults.Json(new OwnerSessionResponse(new NodeRef(NodeType.Owner, signedIn.Value.OwnerId).ToString(), signedIn.Value.ExpiresAt), statusCode: status)
        : Send.Failure(signedIn.Error!);

    private static IResult Count(QxResult<int> passkeys, int status) => passkeys.IsSuccess
        ? TypedResults.Json(new OwnerPasskeysResponse(passkeys.Value), statusCode: status)
        : Send.Failure(passkeys.Error!);
}
