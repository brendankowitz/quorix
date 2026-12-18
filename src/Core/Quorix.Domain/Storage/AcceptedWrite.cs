// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// The message put on the accepted queue once a write is validated: the node (with its version for
/// versioned nodes) and its content hash. Workers project, log and schedule from it; replays are harmless
/// because every downstream write is idempotent on (node, hash).
/// </summary>
public sealed record AcceptedWrite(NodeRef Node, int? Version, ContentHash Hash, DateTimeOffset AcceptedAt);
