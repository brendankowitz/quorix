// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Application.Views;

namespace Quorix.Application.Features.Views;

/// <summary>One page of the public strategies list.</summary>
/// <param name="Cursor">A position from an earlier page, or null for the newest.</param>
public sealed record GetStrategiesView(string? Cursor) : IRequest<QxResult<StrategiesView>>;

/// <summary>A strategy page by node reference.</summary>
public sealed record GetStrategyView(string Id) : IRequest<QxResult<StrategyView>>;
