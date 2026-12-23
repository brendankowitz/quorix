// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Application.Search;

/// <summary>
/// An item could not be indexed because its own stored data is damaged. A fault of the search index or of storage is
/// never reported as this, so a rebuild can skip the item without skipping past a fault that hits every item.
/// It names the cause's type and does not carry the cause, because the queue worker logs the whole exception and the
/// cause's message may hold the author's text.
/// </summary>
public sealed class SearchItemUnreadableException(NodeRef node, Exception cause)
    : Exception($"{node} cannot be read for the search index ({cause.GetType().Name}).")
{
    /// <summary>The type of the failure, for a log.</summary>
    public string CauseType { get; } = cause.GetType().Name;
}
