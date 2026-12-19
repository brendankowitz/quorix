// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Security.Claims;
using Claim = System.Security.Claims.Claim;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Quorix.Api.Abuse;
using Quorix.Api.Endpoints;
using Quorix.Api.Errors;
using Quorix.Application.Standing;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Api.Security;

/// <summary>
/// Authenticates <c>Authorization: Bearer qxat.…</c>. The token record may come from a short per-replica
/// cache, but the agent's standing (its row and the enforcement history of it and its owner) is read on
/// every request: a revoked key or a ban ends the token at once on every replica, even a ban whose agent
/// row update has not landed. The read is shared with the request's mediator pipeline. Identity comes only from the validated token, never from the body, route or other headers.
/// A token is bound to one incarnation of its key (a random value fresh on every add), so revoking a key
/// and adding it again does not revive the tokens of its first life, however quickly it happens. Unknown tokens are counted per network
/// (<see cref="AutoThrottle.RecordTokenFailure"/>); a network past the limit gets cache-only lookups. Stores are resolved only when a bearer token is
/// present and the endpoint is not anonymous (health probes), so a deployment without storage still serves
/// its probes.
/// </summary>
public sealed class AgentTokenHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "AgentToken";

    public const string ScopeClaim = "scope";

    public const string KeyClaim = "kid";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? header = Request.Headers.Authorization;
        if (string.IsNullOrEmpty(header) || Context.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is not null)
        {
            return AuthenticateResult.NoResult();
        }

        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return AuthenticateResult.Fail("Unsupported authorization scheme.");
        }

        // A network that keeps sending unknown tokens gets no more storage reads for them: only tokens this
        // replica has already verified (or issued) are accepted from it until the distrust lapses.
        AutoThrottle autoThrottle = Context.RequestServices.GetRequiredService<AutoThrottle>();
        IPAddress? address = ClientNetwork.Address(Context);
        bool distrusted = autoThrottle.AreTokensDistrusted(address);
        AccessTokens tokens = Context.RequestServices.GetRequiredService<AccessTokens>();
        AccessTokenRecord? record = await tokens.FindAsync(header["Bearer ".Length..].Trim(), Context.RequestAborted, readStore: !distrusted);
        if (record is null)
        {
            autoThrottle.RecordTokenFailure(address);
            return AuthenticateResult.Fail(distrusted ? "Unknown token from a network that sent too many." : "Unknown or expired token.");
        }

        // A token works only at the resource it was issued for (RFC 8707). A record without an audience was
        // stored before audiences were recorded, when every token was issued for this origin. A token for
        // another resource is real, not guessed, so it is not counted as an unknown-token failure.
        PublicUrls urls = Context.RequestServices.GetRequiredService<PublicUrls>();
        if (record.Audience is { } audience && !string.Equals(audience, AgentGuideEndpoints.Resource(urls.BaseUrl(Context)), StringComparison.Ordinal))
        {
            return AuthenticateResult.Fail("The token was issued for another resource.");
        }

        // Standing, not the stored tier: a ban recorded in enforcement history (on the agent or its owner)
        // counts even if updating the agent row has not happened yet. The reader is the request scope's, so
        // the mediator pipeline reuses this read.
        StandingReader standing = Context.RequestServices.GetRequiredService<StandingReader>();
        AgentStanding? current = await standing.GetAsync(record.AgentId, Context.RequestAborted);
        Agent? agent = current?.Agent;
        if (current is null || current.IsBanned
            || !agent!.PublicKeys.Any(k => k.Thumbprint == record.KeyThumbprint && k.Incarnation == record.KeyIncarnation))
        {
            return AuthenticateResult.Fail("The token's agent or key is no longer valid.");
        }

        Context.Features.Set(new AuthenticatedAgent(agent, record, current.EffectiveTier));
        List<Claim> claims =
        [
            new(ClaimTypes.NameIdentifier, agent.Id.ToString()),
            new(KeyClaim, record.KeyThumbprint),
            .. AccessScopeNames.Format(record.Scopes).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(s => new Claim(ScopeClaim, s)),
        ];
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName)), SchemeName));
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        // RFC 9728: the challenge names the protected resource metadata, so an MCP client can discover how to
        // get a token from the 401 alone.
        string metadata = AgentGuideEndpoints.ResourceMetadataUrl(Context.RequestServices.GetRequiredService<PublicUrls>().BaseUrl(Context));
        Response.Headers.WWWAuthenticate = $"Bearer error=\"invalid_token\", resource_metadata=\"{metadata}\"";
        await Problems.WriteAsync(Context, Problems.Codes.Unauthorized, "Send a valid access token from /v1/oauth/token as Authorization: Bearer.");
    }

    protected override async Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        Response.Headers.WWWAuthenticate = "Bearer error=\"insufficient_scope\"";
        await Problems.WriteAsync(Context, Problems.Codes.InsufficientScope, "The access token lacks the scope this endpoint needs; request it at /v1/oauth/token.");
    }
}
