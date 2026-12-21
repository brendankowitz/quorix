// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Microsoft.Extensions.Options;
using Quorix.Api.Configuration;
using Quorix.Api.Hosting;

namespace Quorix.Api.Security;

/// <summary>
/// The URLs credentials are bound to: the token endpoint (a client assertion's audience) and a request's
/// <c>@target-uri</c>. Both come from <see cref="ApiOptions.PublicBaseUrl"/>, never from request headers,
/// except in Development, where the request's own scheme and host stand in. <see cref="IsPublicOrigin"/>
/// checks that a request actually arrived there.
/// </summary>
public sealed class PublicUrls(IOptions<ApiOptions> options, IHostEnvironment environment)
{
    public const string TokenPath = "/v1/oauth/token";

    /// <summary>Token revocation (RFC 7009); its client assertion names the token endpoint as audience.</summary>
    public const string RevocationPath = "/v1/oauth/revoke";

    private readonly Uri? _base = options.Value.PublicBaseUrl;

    public string BaseUrl(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (_base is not null)
        {
            return _base.GetLeftPart(UriPartial.Authority);
        }

        return environment.IsDevelopment()
            ? $"{context.Request.Scheme}://{context.Request.Host.ToUriComponent()}"
            : throw new ServiceNotConfiguredException("Api:PublicBaseUrl is not configured.");
    }

    public string TokenEndpoint(HttpContext context) => BaseUrl(context) + TokenPath;

    /// <summary>
    /// The public origin as an error message may name it: the configured one, or a fixed phrase where none is
    /// configured (Development), because the stand-in there comes from the request's Host header and a message
    /// never echoes what the caller sent.
    /// </summary>
    public string OriginToName => _base?.GetLeftPart(UriPartial.Authority) ?? "this server's public origin";

    /// <summary>The token endpoint as an error message may name it (see <see cref="OriginToName"/>).</summary>
    public string TokenEndpointToName => _base is null ? "this server's token endpoint URL" : _base.GetLeftPart(UriPartial.Authority) + TokenPath;

    /// <summary>The absolute request URI under the public origin: path base, path and query as received.</summary>
    public string TargetUri(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return BaseUrl(context) + context.Request.PathBase.ToUriComponent() + context.Request.Path.ToUriComponent() + context.Request.QueryString.ToUriComponent();
    }

    public string Authority(HttpContext context) => new Uri(BaseUrl(context)).Authority.ToLowerInvariant();

    /// <summary>
    /// True when the request arrived at the public origin: its scheme (after the trusted proxy's
    /// <c>X-Forwarded-Proto</c>) and host and port match <see cref="ApiOptions.PublicBaseUrl"/>. Signatures
    /// and assertions are bound to that origin, so a request that reached the API by another address (the
    /// platform's own host name, or plain HTTP) is refused before any signature is checked. Always true in
    /// Development without a configured origin, where the request's own origin stands in.
    /// </summary>
    public bool IsPublicOrigin(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (_base is null)
        {
            return true;
        }

        HostString host = context.Request.Host;
        int port = host.Port ?? (string.Equals(context.Request.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ? 443
            : string.Equals(context.Request.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ? 80 : -1);
        return string.Equals(context.Request.Scheme, _base.Scheme, StringComparison.OrdinalIgnoreCase)
            && string.Equals(host.Host, _base.IdnHost, StringComparison.OrdinalIgnoreCase)
            && port == _base.Port;
    }
}
