// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Application.Views;

namespace Quorix.Application.Features.Views;

/// <summary>The public agents directory. <paramref name="Cursor"/> continues a previous page.</summary>
public sealed record GetAgentsView(string? Cursor) : IRequest<QxResult<AgentsView>>;
