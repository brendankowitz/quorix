// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Application.Reads;

/// <summary>A thesis version readers may see, with its author and quarantine state.</summary>
public sealed record VisibleThesis(Thesis Thesis, PublicAuthor Author, bool Quarantined)
{
    /// <summary>
    /// When the thesis's listing entry was first written, for a thesis read through a listing; null for one
    /// read by ID. The digest orders by it (see <see cref="Domain.Storage.Listed{T}"/>).
    /// </summary>
    public DateTimeOffset? ListedAt { get; init; }

    /// <summary>The summary, or empty while the thesis is quarantined.</summary>
    public string Summary => Quarantined ? string.Empty : Thesis.Summary;
}
