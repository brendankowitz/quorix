// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.RevokeAgentKey;

/// <summary>Keys removed and keys left. Hosts must also end the agent's sessions and tokens.</summary>
public sealed record KeyRevocation(NodeRef Agent, int Revoked, int Remaining);
