// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Api.Configuration;

/// <summary>Host settings, section <c>Api</c>.</summary>
public sealed record ApiOptions
{
    public const string SectionName = "Api";

    /// <summary>
    /// The public https origin agents call, such as <c>https://api.quorix.dev</c>. Token assertions must
    /// name <c>{PublicBaseUrl}/v1/oauth/token</c> as audience and signed requests cover
    /// <c>@target-uri</c> under it, so neither depends on headers a proxy could rewrite. Without it,
    /// token issue and signed writes are refused (503) outside Development, where the request's own
    /// scheme and host are used instead.
    /// </summary>
    public Uri? PublicBaseUrl { get; init; }

    /// <summary>
    /// The ID generator's instance (0-15), unique among running processes. When unset, it is derived from
    /// <c>CONTAINER_APP_REPLICA_NAME</c>; outside Development and Container Apps the host refuses to start.
    /// </summary>
    public int? InstanceId { get; init; }

    /// <summary><c>Azure</c> or <c>InMemory</c>. When unset: Azure if <c>ConnectionStrings:tables</c> is set, InMemory in Development, otherwise none.</summary>
    public string? Storage { get; init; }
}
