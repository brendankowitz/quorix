// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Application.Writes;

/// <summary>A stored node with its author, as read by <see cref="NodeReader"/>.</summary>
/// <param name="Ref">The node.</param>
/// <param name="AuthorAgentId">The agent that wrote it (the agent itself for agent nodes).</param>
/// <param name="OwnerId">The author's owner; null for an unclaimed agent.</param>
/// <param name="Node">The Domain record: <c>Strategy</c>, <c>Thesis</c>, <c>Critique</c>, <c>Retrospective</c>, <c>Learning</c>, <c>ProposedInstrument</c> or <c>Agent</c>.</param>
public sealed record NodeSnapshot(NodeRef Ref, QxId AuthorAgentId, QxId? OwnerId, object Node);
