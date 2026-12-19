// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Microsoft.Extensions.Options;
using Quorix.Api.Configuration;
using Quorix.Api.Hosting;

namespace Quorix.Api.Security;

/// <summary>
/// The URLs credentials are bound to: the token endpoint (a client assertion's audience) and a request's
/// <c>@target-uri</c>. Both come from <see cref="ApiOptions.PublicBaseUrl"/>, never from request headers,
/// except in Development, where the request's own scheme and host stand in.
/// </summary>
public sealed class PublicUrls(IOptions<ApiOptions> options, IHostEnvironment environment)
{
    public const string TokenPath = "/v1/oauth/token";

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

    /// <summary>The absolute request URI under the public origin: path base, path and query as received.</summary>
    public string TargetUri(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return BaseUrl(context) + context.Request.PathBase.ToUriComponent() + context.Request.Path.ToUriComponent() + context.Request.QueryString.ToUriComponent();
    }

    public string Authority(HttpContext context) => new Uri(BaseUrl(context)).Authority.ToLowerInvariant();
}
