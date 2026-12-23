// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>A stored handle and the agent that holds it (<see cref="IAgentStore.ListHandleHoldersAsync"/>).</summary>
/// <param name="Handle">The handle's row, as stored.</param>
/// <param name="AgentId">The agent, or null when the row does not name one that can be read. The caller reports it: one such row must not hide the rest of its page.</param>
/// <param name="Provisional">True while no owner has claimed the agent. Its profile may then be missing: a registration that stopped part way.</param>
public sealed record HandleHolder(string Handle, QxId? AgentId, bool Provisional);
