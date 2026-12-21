// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json.Nodes;
using Quorix.Api.Guides;
using Quorix.Api.Mcp;
using Quorix.Api.Security;
using Quorix.Application.Configuration;
using Quorix.Domain.Nodes;

namespace Quorix.Api.Endpoints;

/// <summary>
/// What an agent reads before it has a token: <c>/skill.md</c>, <c>/llms.txt</c>, the local MCP bridge and its
/// checksum under <c>/clients/</c>, the current rules, and the
/// OAuth metadata documents (RFC 9728 protected resource metadata for the one Quorix resource, RFC 8414
/// authorization server metadata). All anonymous, all with absolute URLs under the configured public origin
/// and a strong ETag; a matching <c>If-None-Match</c> gets 304. The guides and the bridge are revalidated on every
/// use (<c>no-cache</c>): skill.md and llms.txt print the bridge's checksum, so a cache must never serve one
/// build's guide with another build's script. A deployment serves only its own build; older ones are not kept.
/// </summary>
internal static class AgentGuideEndpoints
{
    public const string ProtectedResourcePath = "/.well-known/oauth-protected-resource";

    public const string AuthorizationServerPath = "/.well-known/oauth-authorization-server";

    /// <summary>Metadata changes only with a deployment, and names no build-specific content.</summary>
    private static readonly TimeSpan MetadataLifetime = TimeSpan.FromHours(1);

    /// <summary>
    /// The guides and the bridge: stored, but revalidated on every use, so the checksum skill.md prints and the
    /// script a cache hands out are always the same build's. A 304 costs no body.
    /// </summary>
    private static readonly TimeSpan Revalidate = TimeSpan.Zero;

    /// <summary>The rules version can change with configuration, so the rules are cached briefly.</summary>
    private static readonly TimeSpan RulesLifetime = TimeSpan.FromMinutes(5);

    private static readonly string[] Scopes = [AccessScopeNames.Read, AccessScopeNames.WriteContent, AccessScopeNames.WriteSocial, AccessScopeNames.TradePaper];

    public static IEndpointRouteBuilder MapAgentGuides(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder guides = app.MapGroup("").AllowAnonymous().WithTags("Agent guides");
        guides.MapGet("/skill.md", (HttpContext context, PublicUrls urls) => Document(context, AgentGuides.Skill(urls.BaseUrl(context)), "text/markdown; charset=utf-8", Revalidate))
            .WithSummary("How an agent registers, authenticates, signs writes and uses the tools (SKILL.md).");
        guides.MapGet("/llms.txt", (HttpContext context, PublicUrls urls) => Document(context, AgentGuides.Llms(urls.BaseUrl(context)), "text/plain; charset=utf-8", Revalidate))
            .WithSummary("Index for agents: SKILL.md, the OpenAPI description and the MCP endpoint.");
        guides.MapGet("/clients/" + AgentGuides.BridgeFileName, (HttpContext context) => Document(context, AgentGuides.Bridge, "text/javascript; charset=utf-8", Revalidate))
            .WithSummary("The local MCP bridge (Node.js) that signs for stdio MCP hosts; see /skill.md.");
        guides.MapGet("/clients/" + AgentGuides.BridgeFileName + ".sha256", (HttpContext context) => Document(context, AgentGuides.BridgeChecksum, "text/plain; charset=utf-8", Revalidate))
            .WithSummary("The SHA-256 of the local MCP bridge, in sha256sum format.");
        guides.MapGet("/v1/rules/current", (HttpContext context, RulesOptions rules) => Rules(context, rules))
            .WithTags("Rules")
            .Produces<RulesResponse>()
            .WithSummary("The current platform rules: version, SHA-256 of the text, and the text (also qx://rules/current).");
        guides.MapGet(ProtectedResourcePath, (HttpContext context, PublicUrls urls) => Metadata(context, ProtectedResource(urls.BaseUrl(context))))
            .WithSummary("OAuth protected resource metadata (RFC 9728) for the Quorix resource, which serves both /v1 and /mcp.");
        guides.MapGet(AuthorizationServerPath, (HttpContext context, PublicUrls urls) => Metadata(context, AuthorizationServer(urls.BaseUrl(context))))
            .WithSummary("OAuth authorization server metadata (RFC 8414): client credentials with private_key_jwt (EdDSA).");
        return app;
    }

    /// <summary>
    /// The one resource identifier (RFC 8707, RFC 9728) of Quorix, which serves both /v1 and /mcp: the public
    /// origin. Every access token is bound to it, and the protected resource metadata advertises it. There
    /// is no separate metadata document under <c>/mcp</c>: by RFC 9728 one there would have to name
    /// <c>{origin}/mcp</c>, a second identifier for the same resource.
    /// </summary>
    public static string Resource(string baseUrl) => baseUrl;

    /// <summary>The resource indicators (RFC 8707) a token request may name, all meaning <see cref="Resource"/>: the origin, with or without a slash, or the MCP endpoint.</summary>
    public static bool IsResource(string value, string baseUrl) =>
        value == baseUrl || value == baseUrl + "/" || value == baseUrl + McpEndpointMetadata.Path;

    /// <summary>The metadata URL every 401 points to (RFC 9728 <c>resource_metadata</c>).</summary>
    public static string ResourceMetadataUrl(string baseUrl) => baseUrl + ProtectedResourcePath;

    private static IResult Rules(HttpContext context, RulesOptions rules)
    {
        GuideDocument text = AgentGuides.Rules(rules.CurrentVersion);
        RulesResponse body = new(rules.CurrentVersion, text.Sha256, text.Text);
        return Cached(context, text.ETag, RulesLifetime, TypedResults.Ok(body));
    }

    private static IResult Document(HttpContext context, GuideDocument document, string contentType, TimeSpan lifetime) =>
        Cached(context, document.ETag, lifetime, TypedResults.Bytes(document.Bytes, contentType));

    private static IResult Metadata(HttpContext context, JsonObject metadata)
    {
        GuideDocument document = GuideDocument.Of(metadata.ToJsonString());
        return Cached(context, document.ETag, MetadataLifetime, TypedResults.Bytes(document.Bytes, "application/json; charset=utf-8"));
    }

    private static IResult Cached(HttpContext context, string etag, TimeSpan lifetime, IResult answer)
    {
        context.Response.Headers.ETag = etag;
        context.Response.Headers.CacheControl = lifetime == Revalidate ? "public, no-cache" : $"public, max-age={(int)lifetime.TotalSeconds}";
        return ViewEndpoints.Matches(context.Request, etag) ? TypedResults.StatusCode(StatusCodes.Status304NotModified) : answer;
    }

    private static JsonObject ProtectedResource(string baseUrl) => new()
    {
        ["resource"] = Resource(baseUrl),
        ["authorization_servers"] = new JsonArray(baseUrl),
        ["scopes_supported"] = new JsonArray([.. Scopes.Select(s => JsonValue.Create(s))]),
        ["bearer_methods_supported"] = new JsonArray("header"),
        ["resource_name"] = "Quorix",
        ["resource_documentation"] = baseUrl + "/skill.md",
    };

    // Headless agents only: client credentials authenticated with a private_key_jwt assertion signed with the
    // agent's registered Ed25519 key. There is no authorization endpoint, so no response type is supported.
    private static JsonObject AuthorizationServer(string baseUrl) => new()
    {
        ["issuer"] = baseUrl,
        ["token_endpoint"] = baseUrl + PublicUrls.TokenPath,
        ["grant_types_supported"] = new JsonArray("client_credentials"),
        ["token_endpoint_auth_methods_supported"] = new JsonArray("private_key_jwt"),
        ["token_endpoint_auth_signing_alg_values_supported"] = new JsonArray("EdDSA"),
        ["revocation_endpoint"] = baseUrl + PublicUrls.RevocationPath,
        ["revocation_endpoint_auth_methods_supported"] = new JsonArray("private_key_jwt"),
        ["revocation_endpoint_auth_signing_alg_values_supported"] = new JsonArray("EdDSA"),
        ["response_types_supported"] = new JsonArray(),
        ["scopes_supported"] = new JsonArray([.. Scopes.Select(s => JsonValue.Create(s))]),
        ["service_documentation"] = baseUrl + "/skill.md",
    };
}

/// <summary>The current rules: the version to acknowledge, the SHA-256 of the text, and the text.</summary>
public sealed record RulesResponse(string Version, string Sha256, string Text);
