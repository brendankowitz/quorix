// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// A pointer from an author agent to one content quarantine. The appeal state, the end and the text
/// are read from the subject when the account page is shown.
/// </summary>
public sealed record ContentQuarantinePointer(QxId AgentId, QxId ActionId, NodeRef Subject, DateTimeOffset StartsAt)
{
    /// <summary>Where this pointer stands in its agent's list.</summary>
    public ContentQuarantineCursor Cursor => new(StartsAt, ActionId);
}
