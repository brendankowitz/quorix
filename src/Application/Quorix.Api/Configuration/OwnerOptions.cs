// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Api.Configuration;

/// <summary>
/// Human sign-in (owners and moderators), section <c>Owners</c>. See
/// docs/adr/adr-2612-owner-passkeys-and-sessions.md. Sign-in works only when <see cref="RelyingPartyId"/>,
/// <see cref="WebOrigins"/> and (outside Development) <see cref="DataKey"/> are all set; until then every owner
/// and moderator endpoint refuses its caller.
/// </summary>
public sealed record OwnerOptions
{
    public const string SectionName = "Owners";

    /// <summary>The WebAuthn relying party ID: the web site's registrable domain, such as <c>quorix.markets</c>.</summary>
    public string? RelyingPartyId { get; init; }

    /// <summary>
    /// The exact origins of the web site's pages, such as <c>https://quorix.markets</c>. Only these may run a
    /// passkey ceremony, call an owner endpoint or receive CORS headers. Each must be https (http is accepted
    /// for <c>localhost</c> only) and its host must be the relying party ID or a subdomain of it.
    /// </summary>
    public IReadOnlyList<string> WebOrigins { get; init; } = [];

    /// <summary>
    /// Base64 secret of at least 32 bytes that seals passkey records, owner emails and ceremony state. It must
    /// stay the same across deployments: without it nothing stored can be read. In Development a random
    /// per-process key is used when it is unset.
    /// </summary>
    public string? DataKey { get; init; }

    /// <summary>Earlier values of <see cref="DataKey"/>, which still open what they sealed. New data uses <see cref="DataKey"/>.</summary>
    public IReadOnlyList<string> RetiredDataKeys { get; init; } = [];

    /// <summary>How long a session lasts from sign-in. It is not renewed.</summary>
    public TimeSpan SessionLifetime { get; init; } = TimeSpan.FromHours(12);

    /// <summary>How long a passkey ceremony may take from its options to its completion.</summary>
    public TimeSpan CeremonyLifetime { get; init; } = TimeSpan.FromMinutes(5);
}
