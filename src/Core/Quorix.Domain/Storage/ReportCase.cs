// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// The open moderation case of one reported node: every report on the node belongs to it until a moderator
/// decides it. Immutable; a decided case is closed and a later report opens a new one.
/// </summary>
/// <param name="Id">The case: the ID of the report that opened it, so no ID is minted for it.</param>
/// <param name="Target">The reported node (content or agent).</param>
/// <param name="OpenedAt">When that report was filed.</param>
public sealed record ReportCase(QxId Id, NodeRef Target, DateTimeOffset OpenedAt);
