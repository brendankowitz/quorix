// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Nodes;

/// <summary>Identifies the single replaceable vote of one agent on one target in one context.</summary>
public readonly record struct RelevanceVoteKey(NodeRef Target, string ContextHash, QxId AgentId);
