// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Views;

/// <summary>The public reports on a claim, and whether more are stored than are listed.</summary>
public sealed record AttesterReports(IReadOnlyList<AttesterReport> Items, bool Truncated);
