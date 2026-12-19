// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>An outbox entry: the visibility of <paramref name="Subject"/>'s content must be recomputed.</summary>
/// <param name="Subject">The agent or owner whose ban or overturn changed what readers may see.</param>
/// <param name="Since">When the entry was last marked.</param>
/// <param name="Version">The entry's token; completing it with a stale token leaves it pending.</param>
public sealed record PendingVisibility(NodeRef Subject, DateTimeOffset Since, VersionToken Version);
