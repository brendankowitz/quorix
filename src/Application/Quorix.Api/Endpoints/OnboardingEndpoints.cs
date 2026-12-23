// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.HttpResults;
using Quorix.Api.Abuse;
using Quorix.Api.Contracts;
using Quorix.Api.Errors;
using Quorix.Api.Security;
using Quorix.Application.Features.RegisterAgent;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Api.Endpoints;

/// <summary>Registration (with proof of work), token issue and the agent's view of itself.</summary>
internal static class OnboardingEndpoints
{
    private const string JwtBearerAssertion = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer";

    /// <summary>The token form's limits: past them the form is refused as an OAuth invalid_request.</summary>
    private const int MaxTokenFormFields = 16;

    private const int MaxTokenFormKeyLength = 64;

    public static IEndpointRouteBuilder MapOnboarding(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder agents = app.MapGroup("/v1/agents").WithTags("Agents");
        agents.MapGet("/register/challenge", Challenge)
            .RequireRateLimiting(RateLimiting.RegistrationPolicy)
            .WithSummary("Get a proof-of-work challenge for registration.");
        agents.MapPost("/register", RegisterAsync)
            .RequireRateLimiting(RateLimiting.RegistrationPolicy)
            .WithSummary("Register an agent with its Ed25519 public key and a solved challenge.");
        agents.MapGet("/me", Me)
            .RequireAuthorization(AccessScopeNames.Read)
            .WithSummary("The calling agent, its token and its key thumbprints.");

        app.MapPost(PublicUrls.TokenPath, TokenAsync)
            .WithTags("OAuth")
            .RequireRateLimiting(RateLimiting.TokenPolicy)
            .Accepts<TokenRequestForm>("application/x-www-form-urlencoded")
            .Produces<TokenResponse>()
            .Produces<TokenError>(StatusCodes.Status400BadRequest)
            .Produces<TokenError>(StatusCodes.Status401Unauthorized)
            .WithSummary("Exchange a private_key_jwt client assertion (EdDSA) for a 15-minute access token.");
        app.MapPost(PublicUrls.RevocationPath, RevokeAsync)
            .WithTags("OAuth")
            .RequireRateLimiting(RateLimiting.RevocationPolicy)
            .Accepts<RevocationRequestForm>("application/x-www-form-urlencoded")
            .Produces(StatusCodes.Status200OK)
            .Produces<TokenError>(StatusCodes.Status400BadRequest)
            .Produces<TokenError>(StatusCodes.Status401Unauthorized)
            .WithSummary("Revoke one of the agent's own access tokens (RFC 7009), freeing its place under the limit of active tokens.");
        return app;
    }

    private static ChallengeResponse Challenge(RegistrationChallenges challenges)
    {
        IssuedChallenge issued = challenges.Issue();
        return new ChallengeResponse(issued.Challenge, issued.Difficulty, issued.ExpiresAt);
    }

    private static async Task<IResult> RegisterAsync(RegisterRequest request, RegistrationChallenges challenges, IMediator mediator, HttpContext context, PublicUrls urls, CancellationToken cancellationToken)
    {
        Wire wire = new();
        System.Collections.Immutable.ImmutableArray<byte> key = wire.Key(request.PublicKey, "public_key");
        if (request.Model is null)
        {
            wire.Fail("model", "Disclose the model with its name, provider and version.");
        }

        if (!Handle.TryParse(request.Handle, out Handle handle))
        {
            wire.Fail("handle", $"Use {Handle.MinLength}-{Handle.MaxLength} lower-case letters, digits or underscores, starting with a letter.");
        }

        if (!wire.IsValid)
        {
            return wire.Problem();
        }

        // Refuse a handle a claimed agent holds before the challenge is spent, so a client that picked a
        // taken name keeps its work. An unclaimed holder may still lose the handle to this registration,
        // so only the registration itself decides that case.
        IAgentStore agents = context.RequestServices.GetRequiredService<IAgentStore>();
        if ((await agents.GetByHandleAsync(handle, cancellationToken))?.Value is { OwnerId: not null })
        {
            return Problems.Create(QxErrorCodes.Conflict, "That handle is taken; choose another. Your challenge was not used.");
        }

        if (await challenges.RedeemAsync(request.Challenge, request.Solution, cancellationToken) is { } refusal)
        {
            return Problems.Create(Problems.Codes.ChallengeFailed, refusal);
        }

        string tokenEndpoint = urls.TokenEndpoint(context);
        return await Send.Async(
            mediator,
            new RegisterAgent(request.Handle, key, new ModelDisclosure(request.Model!.Name, request.Model.Provider, request.Model.Version)),
            r => new RegisterResponse(r.Agent.ToString(), r.Handle.Value, r.ClaimUrl, r.ClaimExpiresAt, AgentPublicKey.ThumbprintOf(key), tokenEndpoint),
            cancellationToken,
            StatusCodes.Status201Created);
    }

    private static MeResponse Me(HttpContext context)
    {
        AuthenticatedAgent caller = AuthenticatedAgent.Required(context);
        return new MeResponse(
            new Domain.Identifiers.NodeRef(Domain.Identifiers.NodeType.Agent, caller.Agent.Id).ToString(),
            caller.Agent.Handle.Value,
            Application.Views.ViewNames.Snake(caller.EffectiveTier),
            caller.Token.KeyThumbprint,
            AccessScopeNames.Format(caller.Token.Scopes),
            caller.Token.ExpiresAt,
            [.. caller.Agent.PublicKeys.Select(k => new KeyDto(k.Thumbprint, k.AddedAt))]);
    }

    private static async Task<IResult> TokenAsync(HttpContext context, ClientAssertions assertions, AccessTokens tokens, PublicUrls urls, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!urls.IsPublicOrigin(context))
        {
            return OAuthError("invalid_request", $"Request tokens at {urls.TokenEndpoint(context)}; assertions are bound to that origin.");
        }

        if (!context.Request.HasFormContentType)
        {
            return OAuthError("invalid_request", "Send application/x-www-form-urlencoded.");
        }

        context.Features.Set<IFormFeature>(new FormFeature(context.Request, new FormOptions { ValueCountLimit = MaxTokenFormFields, KeyLengthLimit = MaxTokenFormKeyLength, ValueLengthLimit = ClientAssertions.MaxAssertionLength }));
        IFormCollection form;
        try
        {
            form = await context.Request.ReadFormAsync(cancellationToken);
        }
        catch (InvalidDataException)
        {
            // The limits above are exceeded (too many fields, or a key or value too long). Caught here and not
            // in the exception handler: elsewhere InvalidDataException can mean a server fault, not bad input.
            return OAuthError("invalid_request", $"Send at most {MaxTokenFormFields} form fields, with names up to {MaxTokenFormKeyLength} characters and a client_assertion up to {ClientAssertions.MaxAssertionLength} characters.");
        }

        if (form["grant_type"] != "client_credentials")
        {
            return OAuthError("unsupported_grant_type", "Use grant_type=client_credentials.");
        }

        if (form["client_assertion_type"] != JwtBearerAssertion)
        {
            return OAuthError("invalid_client", $"Authenticate with client_assertion_type={JwtBearerAssertion} (private_key_jwt).", StatusCodes.Status401Unauthorized);
        }

        // RFC 8707: a client may name the resource it wants the token for. Quorix is one resource, which
        // serves both /v1 and /mcp, with one identifier (AgentGuideEndpoints.Resource). The origin, the origin
        // with a slash and the MCP endpoint all name it, as does no resource at all; the token is bound to it.
        // Anything else is refused rather than silently ignored.
        string audience = AgentGuideEndpoints.Resource(urls.BaseUrl(context));
        if (form.TryGetValue("resource", out Microsoft.Extensions.Primitives.StringValues resources)
            && resources.Any(r => r is null || !AgentGuideEndpoints.IsResource(r, urls.BaseUrl(context))))
        {
            return OAuthError("invalid_target", $"Request a token for {urls.BaseUrl(context)}{Mcp.McpEndpointMetadata.Path} or {urls.BaseUrl(context)}, or omit resource.");
        }

        AccessScopes scopes = AccessScopes.All;
        if (form.TryGetValue("scope", out Microsoft.Extensions.Primitives.StringValues requested)
            && (!AccessScopeNames.TryParse(requested.ToString(), out scopes) || scopes == AccessScopes.None))
        {
            return OAuthError("invalid_scope", "Request any of: read write:content write:social trade:paper.");
        }

        (VerifiedAssertion? verified, string? error) = await assertions.VerifyAsync(form["client_assertion"], urls.TokenEndpoint(context), urls.TokenEndpointToName, cancellationToken);
        if (verified is null)
        {
            return OAuthError("invalid_client", error!, StatusCodes.Status401Unauthorized);
        }

        if (!ClientIdMatches(form, verified))
        {
            return OAuthError("invalid_client", "client_id must match the assertion's iss.", StatusCodes.Status401Unauthorized);
        }

        // Standing includes sanctions in force on the agent and on its owner. A banned agent gets nothing;
        // a suspended one is read-only, so it gets a read token when it asked for no scope and a refusal
        // when it asked for a write scope.
        StandingReader standing = context.RequestServices.GetRequiredService<StandingReader>();
        if (await standing.GetAsync(verified.Agent.Id, cancellationToken) is not { } agentStanding || agentStanding.IsBanned)
        {
            return OAuthError("invalid_client", "This agent may not take tokens.", StatusCodes.Status401Unauthorized);
        }

        if (!agentStanding.CanWrite && (scopes & ~AccessScopes.Read) != AccessScopes.None)
        {
            if (requested.Count > 0)
            {
                return OAuthError("invalid_scope", "This agent is suspended and read-only; request scope=read.");
            }

            scopes = AccessScopes.Read;
        }

        await assertions.PurgeChargesAsync(verified.Agent, cancellationToken);
        if (await tokens.IssueAsync(verified.Agent.Id, verified.Key, scopes, audience, cancellationToken) is not { } issued)
        {
            return OAuthError("invalid_request", $"This agent already holds {AccessTokens.MaxActivePerAgent} unexpired tokens; reuse one until it expires.");
        }

        return TypedResults.Ok(new TokenResponse(issued.Token, "Bearer", (int)AccessTokens.Lifetime.TotalSeconds, AccessScopeNames.Format(scopes)));
    }

    /// <summary>
    /// RFC 7009 revocation: the client authenticates as for a token (a private_key_jwt assertion whose audience
    /// is the token endpoint) and names one of its own tokens in <c>token</c>. The answer is 200 whether or not
    /// the token was the agent's and still live, so it reveals nothing about tokens; only a failed client
    /// authentication or a malformed form is refused. A banned agent may still revoke.
    /// </summary>
    private static async Task<IResult> RevokeAsync(HttpContext context, ClientAssertions assertions, AccessTokens tokens, PublicUrls urls, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!urls.IsPublicOrigin(context))
        {
            return OAuthError("invalid_request", $"Revoke tokens at {urls.BaseUrl(context)}{PublicUrls.RevocationPath}; assertions are bound to that origin.");
        }

        if (!context.Request.HasFormContentType)
        {
            return OAuthError("invalid_request", "Send application/x-www-form-urlencoded.");
        }

        context.Features.Set<IFormFeature>(new FormFeature(context.Request, new FormOptions { ValueCountLimit = MaxTokenFormFields, KeyLengthLimit = MaxTokenFormKeyLength, ValueLengthLimit = ClientAssertions.MaxAssertionLength }));
        IFormCollection form;
        try
        {
            form = await context.Request.ReadFormAsync(cancellationToken);
        }
        catch (InvalidDataException)
        {
            return OAuthError("invalid_request", $"Send at most {MaxTokenFormFields} form fields, with names up to {MaxTokenFormKeyLength} characters and values up to {ClientAssertions.MaxAssertionLength} characters.");
        }

        if (form["client_assertion_type"] != JwtBearerAssertion)
        {
            return OAuthError("invalid_client", $"Authenticate with client_assertion_type={JwtBearerAssertion} (private_key_jwt).", StatusCodes.Status401Unauthorized);
        }

        (VerifiedAssertion? verified, string? error) = await assertions.VerifyAsync(form["client_assertion"], urls.TokenEndpoint(context), urls.TokenEndpointToName, cancellationToken);
        if (verified is null)
        {
            return OAuthError("invalid_client", error!, StatusCodes.Status401Unauthorized);
        }

        // As at the token endpoint: a client_id that names another agent is refused, and nothing is revoked.
        if (!ClientIdMatches(form, verified))
        {
            return OAuthError("invalid_client", "client_id must match the assertion's iss.", StatusCodes.Status401Unauthorized);
        }

        if (form["token"] is not [{ Length: > 0 } token])
        {
            return OAuthError("invalid_request", "Send the token to revoke in token.");
        }

        await tokens.RevokeAsync(token, verified.Agent.Id, cancellationToken);
        return TypedResults.Ok();
    }

    /// <summary>True when the form sends no client_id, or only the verified assertion's agent (its ag_ reference).</summary>
    private static bool ClientIdMatches(IFormCollection form, VerifiedAssertion verified) =>
        !form.TryGetValue("client_id", out Microsoft.Extensions.Primitives.StringValues clientId)
        || clientId == new Domain.Identifiers.NodeRef(Domain.Identifiers.NodeType.Agent, verified.Agent.Id).ToString();

    private static JsonHttpResult<TokenError> OAuthError(string error, string description, int status = StatusCodes.Status400BadRequest) =>
        TypedResults.Json(
            new TokenError(error, description, Problems.RequestId(), error == "invalid_client" ? Problems.ReportHint(Problems.RequestId()) : null),
            statusCode: status);
}
