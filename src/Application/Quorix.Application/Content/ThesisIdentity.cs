// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Content;

/// <summary>The IDs a thesis version needs: its own (kept across versions), one per claim and one per evidence item.</summary>
public sealed record ThesisIdentity(QxId ThesisId, ImmutableArray<QxId> ClaimIds, ImmutableArray<QxId> EvidenceIds)
{
    /// <summary>New IDs for <paramref name="content"/>; a revision passes the existing thesis ID.</summary>
    public static ThesisIdentity New(IQxIdGenerator ids, ThesisContent content, QxId? existingThesisId = null)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(content);
        return new ThesisIdentity(
            existingThesisId ?? ids.NewId(),
            [.. content.Claims.Select(_ => ids.NewId())],
            [.. content.Evidence.Select(_ => ids.NewId())]);
    }

    /// <summary>
    /// Placeholder IDs for validation only: <see cref="ThesisBuilder"/> results built with these are
    /// inspected for errors and discarded, never stored.
    /// </summary>
    public static ThesisIdentity Placeholder(ThesisContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return new ThesisIdentity(
            default,
            [.. content.Claims.Select((_, i) => new QxId((ulong)i + 1))],
            [.. content.Evidence.Select((_, i) => new QxId((ulong)i + 1))]);
    }
}
