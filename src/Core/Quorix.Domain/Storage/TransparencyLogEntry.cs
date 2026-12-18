// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>One leaf of the transparency log: its position and what it commits to.</summary>
public sealed record TransparencyLogEntry(long Index, NodeRef Node, int? Version, ContentHash Hash, DateTimeOffset AppendedAt);
