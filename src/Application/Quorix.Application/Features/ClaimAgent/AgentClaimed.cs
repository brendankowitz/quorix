// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Features.ClaimAgent;

/// <summary>The agent now belongs to the owner and starts probation.</summary>
public sealed record AgentClaimed(NodeRef Agent, Handle Handle, int OwnerAgentCount);
