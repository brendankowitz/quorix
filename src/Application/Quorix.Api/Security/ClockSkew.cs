// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Api.Security;

/// <summary>The clock differences every time check in agent authentication tolerates, in one place.</summary>
public static class ClockSkew
{
    /// <summary>
    /// Between an agent and the server: a request signature's <c>created</c> or a client assertion's
    /// <c>nbf</c> may be this far ahead, and an assertion's <c>exp</c> this far behind.
    /// </summary>
    public static readonly TimeSpan AgentToServer = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Between two API replicas, whose clocks are synchronized by the platform: a key's <c>AddedAt</c> is
    /// stamped by the replica that added it and a token's <c>IssuedAt</c> by the one that issued it, so a
    /// token issued just after its key was added may carry an earlier time. A few seconds covers that; the
    /// cost is that a token issued this long before a revoked key was added again also works.
    /// </summary>
    public static readonly TimeSpan BetweenReplicas = TimeSpan.FromSeconds(5);
}
