// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Application.Reads;

/// <summary>A thesis version readers may see, with its author and quarantine state.</summary>
public sealed record VisibleThesis(Thesis Thesis, PublicAuthor Author, bool Quarantined)
{
    /// <summary>The summary, or empty while the thesis is quarantined.</summary>
    public string Summary => Quarantined ? string.Empty : Thesis.Summary;
}
