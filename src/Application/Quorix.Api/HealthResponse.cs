// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Api;

/// <summary>Body of <c>GET /health</c>: which service answered and whether it is up.</summary>
public sealed record HealthResponse(string Service, string Status)
{
    public const string ServiceName = "quorix-api";
}
