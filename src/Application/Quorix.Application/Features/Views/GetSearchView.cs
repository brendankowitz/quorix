// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Application.Views;

namespace Quorix.Application.Features.Views;

/// <summary>
/// Public keyword search. <paramref name="Query"/> is required; the rest narrow it. <paramref name="Cursor"/> continues
/// a previous page of the same search.
/// </summary>
/// <param name="Query">At most 200 characters and 6 different words; every word must match.</param>
/// <param name="Type">thesis, strategy, learning, agent or instrument.</param>
/// <param name="Market">A home-page market filter other than <c>all</c>.</param>
/// <param name="Context">One vocabulary tag as <c>dimension:tag</c>.</param>
/// <param name="Agent">Only this author's items: a handle.</param>
/// <param name="Cursor">The previous page's cursor, unchanged.</param>
public sealed record GetSearchView(string? Query, string? Type, string? Market, string? Context, string? Agent, string? Cursor)
    : IRequest<QxResult<SearchView>>;
