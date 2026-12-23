// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Resolution;

namespace Quorix.Domain.Storage;

/// <summary>One stored price report, as a listing gives it (<see cref="IReportedPriceStore.ListNewestAsync"/>).</summary>
/// <param name="Agent">The agent's ID by the row's key, as stored: text, because the key can be damaged too.</param>
/// <param name="Report">The report, or null when its row cannot be read. The caller logs it: one such row must not hide the others.</param>
/// <param name="Error">What was wrong with the row when <paramref name="Report"/> is null: the exception's type name.</param>
public sealed record StoredReportedPrice(string Agent, ReportedPrice? Report, string? Error = null);
