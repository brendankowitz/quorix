// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Nodes;

/// <summary>One version of a versioned node (a thesis or a strategy): its ID and version number (1-based).</summary>
public readonly record struct VersionRef(QxId Id, int Version)
{
    public override string ToString() => $"{Id}/v{Version}";
}
