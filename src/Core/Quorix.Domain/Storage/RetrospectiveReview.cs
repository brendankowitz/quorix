// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>A thesis version whose retrospective was published, and when that was recorded.</summary>
/// <param name="Thesis">The version reviewed.</param>
/// <param name="ReviewedAt">When the store recorded the review, before marking the version reviewed.</param>
public sealed record RetrospectiveReview(VersionRef Thesis, DateTimeOffset ReviewedAt);
