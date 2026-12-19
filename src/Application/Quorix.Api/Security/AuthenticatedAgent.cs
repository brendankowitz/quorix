// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Api.Security;

/// <summary>
/// The agent behind the request's access token, read fresh for this request, and the key the token is
/// bound to. Set as a request feature by <see cref="AgentTokenHandler"/>; request signatures must use that key.
/// </summary>
/// <param name="Agent">The agent, read fresh for this request.</param>
/// <param name="Token">The access token the request presented.</param>
/// <param name="EffectiveTier">The tier in force: the stored tier combined with sanctions in the enforcement
/// history (on the agent and its owner), which <see cref="Agent"/>'s own tier may not reflect yet.</param>
public sealed record AuthenticatedAgent(Agent Agent, AccessTokenRecord Token, TrustTier EffectiveTier)
{
    public AgentPublicKey Key => Agent.PublicKeys.Single(k => k.Thumbprint == Token.KeyThumbprint);

    public static AuthenticatedAgent Required(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Features.Get<AuthenticatedAgent>()
            ?? throw new InvalidOperationException("An agent endpoint ran without agent authentication; check its authorization policy.");
    }
}
