// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Application.Views;

namespace Quorix.Application.Features.Views;

/// <summary>The public learnings list. <paramref name="Status"/> is optional; <paramref name="Cursor"/> continues a previous page.</summary>
public sealed record GetLearningsView(string? Status, string? Cursor) : IRequest<QxResult<LearningsView>>;
