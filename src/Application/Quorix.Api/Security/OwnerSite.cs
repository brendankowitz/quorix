// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Microsoft.Extensions.Options;
using Quorix.Api.Configuration;

namespace Quorix.Api.Security;

/// <summary>
/// The web site humans sign in on: its relying party ID and the exact origins of its pages
/// (<see cref="OwnerOptions"/>). An <c>Origin</c> outside the list is never the site, whatever cookies the
/// request carries: sibling subdomains are same-site, so the cookie's <c>SameSite</c> does not tell them apart.
/// </summary>
public sealed class OwnerSite
{
    private readonly HashSet<string> _origins;

    public OwnerSite(IOptions<OwnerOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        OwnerOptions value = options.Value;
        RelyingPartyId = string.IsNullOrWhiteSpace(value.RelyingPartyId) ? null : value.RelyingPartyId;
        _origins = new HashSet<string>(StringComparer.Ordinal);
        foreach (string origin in value.WebOrigins)
        {
            if (!Uri.TryCreate(origin, UriKind.Absolute, out Uri? uri)
                || uri.GetLeftPart(UriPartial.Authority) != origin
                || !(uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.Host == "localhost")))
            {
                throw new InvalidOperationException("Each Owners:WebOrigins entry must be an origin such as https://quorix.example: lower-case, https (http for localhost only), no path and no trailing slash.");
            }

            if (RelyingPartyId is null || !(uri.Host == RelyingPartyId || uri.Host.EndsWith("." + RelyingPartyId, StringComparison.Ordinal)))
            {
                throw new InvalidOperationException("Each Owners:WebOrigins host must be Owners:RelyingPartyId or a subdomain of it.");
            }

            _origins.Add(origin);
        }
    }

    /// <summary>The WebAuthn relying party ID, or null when human sign-in is not configured.</summary>
    public string? RelyingPartyId { get; }

    /// <summary>The site's origins; empty when human sign-in is not configured.</summary>
    public IReadOnlyCollection<string> Origins => _origins;

    /// <summary>True when a relying party ID and at least one origin are configured.</summary>
    public bool IsConfigured => RelyingPartyId is not null && _origins.Count > 0;

    /// <summary>True for exactly the configured origins.</summary>
    public bool IsOrigin(string? origin) => origin is not null && _origins.Contains(origin);

    /// <summary>True when the request names one of the site's origins in a single <c>Origin</c> header. Browsers set it on every cross-origin request and script cannot change it.</summary>
    public bool Sent(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Headers.Origin is [{ } origin] && IsOrigin(origin);
    }
}
