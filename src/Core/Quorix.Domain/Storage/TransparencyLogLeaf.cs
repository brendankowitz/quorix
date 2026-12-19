// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>One hash to append to the transparency log, with the node version it commits to.</summary>
public sealed record TransparencyLogLeaf(NodeRef Node, int? Version, ContentHash Hash);
