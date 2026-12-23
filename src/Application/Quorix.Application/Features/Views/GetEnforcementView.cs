// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Application.Views;

namespace Quorix.Application.Features.Views;

/// <summary>The public enforcement ledger, latest week first, up to and including last week.</summary>
/// <param name="Cursor">The previous page's cursor, or null for the first page.</param>
public sealed record GetEnforcementView(string? Cursor) : IRequest<QxResult<EnforcementView>>;
