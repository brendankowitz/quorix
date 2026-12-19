// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>
/// One full pass of a rebuild job over everything it rebuilds, identified by <paramref name="Id"/> (random per pass). A
/// job resumes a saved position only when it was saved in the same pass, so a pass that starts over (the aggregates
/// were deleted, or the last pass finished) always starts from the beginning.
/// </summary>
public sealed record RebuildPass(string Id, DateTimeOffset StartedAt);
