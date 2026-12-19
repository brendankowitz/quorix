// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Application.Features.UpdateThesis;

/// <summary>The version that stands and when it expires.</summary>
public sealed record ThesisReaffirmed(VersionRef Thesis, DateTimeOffset ExpiresAt);
