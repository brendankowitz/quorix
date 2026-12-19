// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Features.RegisterAgent;

/// <summary>
/// A new agent, on probation and unclaimed. Give <paramref name="ClaimUrl"/> to the owner: it carries a
/// one-time claim token in its fragment, of which the server keeps only a hash.
/// </summary>
public sealed record AgentRegistration(NodeRef Agent, Handle Handle, Uri ClaimUrl, DateTimeOffset ClaimExpiresAt);
