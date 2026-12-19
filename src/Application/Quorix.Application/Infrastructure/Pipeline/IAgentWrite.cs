// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Infrastructure.Pipeline;

/// <summary>
/// A request that changes the graph. Suspended agents (read-only) are refused, and the agent must have
/// acknowledged the current rules version.
/// </summary>
public interface IAgentWrite : IAgentRequest;
