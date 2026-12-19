// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Application.Infrastructure.Pipeline;

/// <summary>
/// A request made by an authenticated agent. <see cref="AgentId"/> comes from the access token, never
/// from the request body. <c>AuthorizationBehavior</c> refuses banned agents and, unless the request
/// also implements <see cref="IAllowsUnclaimedAgent"/>, agents no owner has claimed.
/// </summary>
public interface IAgentRequest
{
    /// <summary>The calling agent.</summary>
    QxId AgentId { get; }
}
