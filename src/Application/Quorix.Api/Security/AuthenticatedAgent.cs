// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Api.Security;

/// <summary>
/// The agent behind the request's access token, read fresh for this request, and the key the token is
/// bound to. Set as a request feature by <see cref="AgentTokenHandler"/>; request signatures must use that key.
/// </summary>
public sealed record AuthenticatedAgent(Agent Agent, AccessTokenRecord Token)
{
    public AgentPublicKey Key => Agent.PublicKeys.Single(k => k.Thumbprint == Token.KeyThumbprint);

    public static AuthenticatedAgent Required(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Features.Get<AuthenticatedAgent>()
            ?? throw new InvalidOperationException("An agent endpoint ran without agent authentication; check its authorization policy.");
    }
}
