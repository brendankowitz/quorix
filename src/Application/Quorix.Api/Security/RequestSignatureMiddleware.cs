// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Primitives;
using Quorix.Api.Errors;
using Quorix.Api.Idempotency;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Api.Security;

/// <summary>
/// Verifies RFC 9421 HTTP Message Signatures on endpoints marked <see cref="RequireSignatureAttribute"/>, and
/// on MCP requests that call a write tool (<see cref="Mcp.McpCallGate"/>), so a write needs the same
/// signature whichever surface carries it.
/// Profile (a subset of the Web Bot Auth draft): exactly one signature; Ed25519 (<c>alg="ed25519"</c>,
/// optional); <c>keyid</c> = the thumbprint of the key the access token is bound to; covered components
/// include <c>@method</c>, <c>@target-uri</c> (under the configured public origin), <c>content-digest</c>
/// (RFC 9530, sha-256, checked against the body) and <c>authorization</c> (the bearer token, so a signature
/// works only with the token, and so the agent, it was made for: one key may belong to several agents); <c>created</c> at most five minutes old and 30 s
/// ahead; optional <c>expires</c> honoured; a <c>nonce</c> of 16 to 128 characters, fresh for every
/// signature. Ed25519 is deterministic and <c>created</c> has one-second resolution, so without the nonce
/// two honest signatures of the same request (a retry) would be byte-identical. Each signature is accepted
/// once (replay store), so a captured request cannot be sent again; a retry is signed afresh and carries
/// the same <c>Idempotency-Key</c>, which the signature must cover (<c>idempotency-key</c>) whenever it is
/// sent, so a captured request cannot be committed under another key or none. Other header components may
/// be covered and must be present.
/// </summary>
public sealed class RequestSignatureMiddleware(RequestDelegate next)
{
    private long _verified;

    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(5);

    /// <summary>How far ahead of the server <c>created</c> may be.</summary>
    public static readonly TimeSpan FutureSkew = ClockSkew.AgentToServer;

    /// <summary>One in this many verified signatures on a replica triggers a purge of the agent's expired markers.</summary>
    public const int PurgeEvery = 8;

    public const int MinNonceLength = 16;

    public const int MaxNonceLength = 128;

    // The authorization header binds the signature to the token it is sent with, and so to one agent: a
    // key may be registered to several agents, and a signature made for one must not act as another.
    private static readonly string[] RequiredComponents = ["@method", "@target-uri", "content-digest", "authorization"];

    /// <summary>Covered whenever the request sends <c>Idempotency-Key</c>.</summary>
    public const string IdempotencyKeyComponent = "idempotency-key";

    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.GetEndpoint()?.Metadata.GetMetadata<RequireSignatureAttribute>() is null
            && context.Features.Get<Mcp.McpGatedCall>() is not { Tool.RequiresSignature: true })
        {
            await next(context);
            return;
        }

        // Authorization normally refuses first; this holds even if an endpoint's policy is ever missing.
        if (context.Features.Get<AuthenticatedAgent>() is not { } caller)
        {
            context.Response.Headers.WWWAuthenticate = "Bearer";
            await Problems.WriteAsync(context, Problems.Codes.Unauthorized, "Signed endpoints need an agent access token from /v1/oauth/token.");
            return;
        }

        // Resolved only here, so requests that need no signature never touch storage.
        PublicUrls urls = context.RequestServices.GetRequiredService<PublicUrls>();
        IUseOnceStore useOnce = context.RequestServices.GetRequiredService<IUseOnceStore>();
        TimeProvider timeProvider = context.RequestServices.GetRequiredService<TimeProvider>();

        BufferedBody? body = await BufferedBody.ReadAsync(context);
        if (body is null)
        {
            return;
        }

        string? failure = await VerifyAsync(context, caller, body, urls, useOnce, timeProvider.GetUtcNow());
        if (failure is not null)
        {
            context.Response.Headers.WWWAuthenticate = "Signature";
            await Problems.WriteAsync(context, Problems.Codes.SignatureInvalid, failure);
            return;
        }

        await next(context);
    }

    private async Task<string?> VerifyAsync(HttpContext context, AuthenticatedAgent caller, BufferedBody body, PublicUrls urls, IUseOnceStore useOnce, DateTimeOffset now)
    {
        if (!urls.IsPublicOrigin(context))
        {
            return $"Send signed requests to {urls.BaseUrl(context)}; signatures are bound to that origin.";
        }

        if (!SignatureInput.TryParse(context.Request.Headers["Signature-Input"], out SignatureInput? input) || input is null)
        {
            return "Sign the request (RFC 9421): send one Signature-Input member covering @method, @target-uri, content-digest and authorization with created, keyid and nonce.";
        }

        if (RequiredComponents.Except(input.Components).Any())
        {
            return "The signature must cover @method, @target-uri, content-digest and authorization.";
        }

        // An uncovered key could be swapped on a captured request before the author sends it, and the
        // author's retry under the original key would then commit a second write. Removing a covered key is
        // refused below: the component list is signed, and every covered header must be present.
        if (context.Request.Headers.ContainsKey(IdempotencyMiddleware.HeaderName) && !input.Components.Contains(IdempotencyKeyComponent))
        {
            return "A request that sends Idempotency-Key must cover idempotency-key in its signature.";
        }

        if (input.KeyId != caller.Token.KeyThumbprint)
        {
            return "keyid must be the thumbprint of the key the access token was issued for.";
        }

        if (input.Nonce is not { Length: >= MinNonceLength and <= MaxNonceLength })
        {
            return "nonce must be a fresh random string of 16 to 128 characters for every signature.";
        }

        if (input.Algorithm is not (null or "ed25519"))
        {
            return "Only alg=\"ed25519\" is accepted.";
        }

        if (input.Created is not { } created || DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(created, 0, 253402300799)) is var at && (at < now - MaxAge || at > now + FutureSkew))
        {
            return "created must be the signing time, at most five minutes ago.";
        }

        if (input.Expires is { } expires && DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(expires, 0, 253402300799)) <= now)
        {
            return "The signature has expired.";
        }

        if (!DigestMatches(context.Request.Headers["Content-Digest"], body.Bytes))
        {
            return "Content-Digest must be sha-256=:base64: of the exact body sent.";
        }

        if (!SignatureInput.TryParseSignature(context.Request.Headers["Signature"], input.Label, out byte[] signature))
        {
            return "Send Signature with the same label as Signature-Input.";
        }

        string? signatureBase = Base(context, input, urls);
        if (signatureBase is null)
        {
            return "A covered component is missing from the request or not supported.";
        }

        if (!Ed25519.Verify(caller.Key.Key.AsSpan(), Encoding.UTF8.GetBytes(signatureBase), signature))
        {
            // Neither message repeats the request's URI, host or anything else the caller sent: only the configured
            // origin and fixed descriptions.
            return WrongOriginOf(context, input, urls, caller, signature) is { } signedAt
                ? $"The signature was made over an @target-uri at {signedAt}; sign @target-uri at the public origin {urls.OriginToName}, followed by this request's path and query exactly as sent."
                : $"The signature does not verify; check the covered components and that @target-uri is the public origin {urls.OriginToName} followed by this request's path and query exactly as sent (a different origin, scheme or port is a common cause).";
        }

        UseOnceKey marker = new(UseOnceKind.RequestSignature, caller.Agent.Id, ContentHash.Of(signature));
        if (!await useOnce.TryUseAsync(marker, at + MaxAge + FutureSkew, context.RequestAborted))
        {
            return "This signature was already used; sign each request afresh.";
        }

        // Markers expire after about five minutes but nothing deletes them on its own. Every PurgeEvery-th
        // signed write on this replica purges up to 100 expired markers of the writing agent, on top of the
        // purge at each token request, so a busy agent's partition stays small.
        // TODO: no scheduled sweep purges the markers of agents that stop writing yet; one would run as a worker job.
        if (Interlocked.Increment(ref _verified) % PurgeEvery == 0)
        {
            await useOnce.PurgeExpiredAsync(marker, now, context.RequestAborted);
        }

        return null;
    }

    /// <summary>
    /// For a signature that does not verify: a fixed description of the origin it does verify under, among those a
    /// client commonly signs by mistake (the address the request reached, the public origin's other scheme, the web
    /// site's origin), or null. The description names no origin, since the address reached comes from the Host
    /// header. Only chooses the error message; the request is refused either way, and no candidate comes from the
    /// signature or its parameters. At most three extra Ed25519 checks, on failures only.
    /// </summary>
    private static string? WrongOriginOf(HttpContext context, SignatureInput input, PublicUrls urls, AuthenticatedAgent caller, byte[] signature)
    {
        if (!input.Components.Contains("@target-uri"))
        {
            return null;
        }

        string expected = urls.BaseUrl(context);
        Uri publicOrigin = new(expected);
        string otherScheme = publicOrigin.Scheme == Uri.UriSchemeHttps ? Uri.UriSchemeHttp : Uri.UriSchemeHttps;
        string twin = otherScheme + "://" + publicOrigin.Authority;
        string received = $"{context.Request.Scheme}://{context.Request.Host.ToUriComponent()}";
        string? site = context.RequestServices.GetService<Application.Configuration.OnboardingOptions>()?.ClaimPage.GetLeftPart(UriPartial.Authority);
        (string? Origin, string Description)[] candidates =
        [
            (received, "the address this request was sent to, not the public origin"),
            (twin, $"the public origin's host under {otherScheme}"),
            (site, "the web site's origin, not the API's"),
        ];
        HashSet<string> tried = new(StringComparer.OrdinalIgnoreCase) { expected };
        foreach ((string? origin, string description) in candidates)
        {
            if (origin is null || !tried.Add(origin))
            {
                continue;
            }

            string? signatureBase = Base(context, input, urls, origin);
            if (signatureBase is not null && Ed25519.Verify(caller.Key.Key.AsSpan(), Encoding.UTF8.GetBytes(signatureBase), signature))
            {
                return description;
            }
        }

        return null;
    }

    /// <summary>The RFC 9421 signature base, or null when a component cannot be produced.</summary>
    public static string? Base(HttpContext context, SignatureInput input, PublicUrls urls) => Base(context, input, urls, targetOrigin: null);

    // targetOrigin replaces the public origin in @target-uri, for WrongOriginOf only.
    private static string? Base(HttpContext context, SignatureInput input, PublicUrls urls, string? targetOrigin)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(urls);
        StringBuilder text = new();
        foreach (string component in input.Components)
        {
            string? value = component switch
            {
                "@method" => context.Request.Method,
                "@target-uri" => targetOrigin is null ? urls.TargetUri(context) : targetOrigin + urls.TargetUri(context)[urls.BaseUrl(context).Length..],
                "@authority" => urls.Authority(context),
                "@path" => context.Request.PathBase.ToUriComponent() + context.Request.Path.ToUriComponent() is { Length: > 0 } path ? path : "/",
                "@query" => context.Request.QueryString.HasValue ? context.Request.QueryString.ToUriComponent() : "?",
                _ when component.StartsWith('@') || !string.Equals(component, component.ToLowerInvariant(), StringComparison.Ordinal) => null,
                _ => Header(context.Request.Headers[component]),
            };
            if (value is null)
            {
                return null;
            }

            text.Append('"').Append(component).Append("\": ").Append(value).Append('\n');
        }

        return text.Append("\"@signature-params\": ").Append(input.Serialize()).ToString();
    }

    private static string? Header(StringValues values) =>
        values.Count == 0 ? null : string.Join(", ", values.Select(v => v?.Trim()));

    private static bool DigestMatches(StringValues header, byte[] body)
    {
        if (header.Count != 1 || header[0] is not { Length: > 0 and <= 1024 } value)
        {
            return false;
        }

        foreach (string member in value.Split(',', StringSplitOptions.TrimEntries))
        {
            if (member.StartsWith("sha-256=:", StringComparison.Ordinal) && member.EndsWith(':') && member.Length > 10)
            {
                try
                {
                    return CryptographicOperations.FixedTimeEquals(Convert.FromBase64String(member[9..^1]), SHA256.HashData(body));
                }
                catch (FormatException)
                {
                    return false;
                }
            }
        }

        return false;
    }
}
