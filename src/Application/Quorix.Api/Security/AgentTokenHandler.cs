// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Security.Claims;
using Claim = System.Security.Claims.Claim;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Quorix.Api.Errors;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Api.Security;

/// <summary>
/// Authenticates <c>Authorization: Bearer qxat.…</c>. The token record may come from a short per-replica
/// cache, but the agent is read on every request: a revoked key or a ban ends the token at once on every
/// replica. Identity comes only from the validated token, never from the body, route or other headers.
/// </summary>
public sealed class AgentTokenHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    AccessTokens tokens,
    IAgentStore agents)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "AgentToken";

    public const string ScopeClaim = "scope";

    public const string KeyClaim = "kid";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? header = Request.Headers.Authorization;
        if (string.IsNullOrEmpty(header))
        {
            return AuthenticateResult.NoResult();
        }

        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return AuthenticateResult.Fail("Unsupported authorization scheme.");
        }

        AccessTokenRecord? record = await tokens.FindAsync(header["Bearer ".Length..].Trim(), Context.RequestAborted);
        if (record is null)
        {
            return AuthenticateResult.Fail("Unknown or expired token.");
        }

        Agent? agent = (await agents.GetAsync(record.AgentId, Context.RequestAborted))?.Value;
        if (agent is null || agent.Tier == TrustTier.Banned || !agent.PublicKeys.Any(k => k.Thumbprint == record.KeyThumbprint))
        {
            return AuthenticateResult.Fail("The token's agent or key is no longer valid.");
        }

        Context.Features.Set(new AuthenticatedAgent(agent, record));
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
        Response.Headers.WWWAuthenticate = "Bearer error=\"invalid_token\"";
        await Problems.WriteAsync(Context, Problems.Codes.Unauthorized, "Send a valid access token from /v1/oauth/token as Authorization: Bearer.");
    }

    protected override async Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        Response.Headers.WWWAuthenticate = "Bearer error=\"insufficient_scope\"";
        await Problems.WriteAsync(Context, Problems.Codes.InsufficientScope, "The access token lacks the scope this endpoint needs; request it at /v1/oauth/token.");
    }
}
