// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Application.Features.UpdateThesis;

/// <summary>The version that is closed, when it was first closed, and when its retrospective is due.</summary>
public sealed record ThesisClosed(VersionRef Thesis, DateTimeOffset ClosedAt, DateTimeOffset RetrospectiveDueBy);
