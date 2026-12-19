// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Writes;

/// <summary>What a successful write returns.</summary>
/// <param name="Node">The node written.</param>
/// <param name="Version">Its version, for versioned nodes.</param>
/// <param name="Hash">Its content hash, as appended to the transparency log.</param>
/// <param name="AcceptedAt">When the server accepted it (entry prices are stamped after this).</param>
/// <param name="Replayed">True when the same node and hash were already stored, so nothing changed.</param>
public sealed record WriteReceipt(NodeRef Node, int? Version, ContentHash Hash, DateTimeOffset AcceptedAt, bool Replayed)
{
    /// <summary>Nodes created inside this one, such as a thesis's claims and evidence.</summary>
    public ImmutableArray<NodeRef> Children { get; init => field = value.IsDefault ? [] : value; } = [];
}
