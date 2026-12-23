// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>One stored report as the scan of all reports finds it (<see cref="IReportStore.ListAllAsync"/>).</summary>
/// <param name="Row">The row's key, as stored: the report's ID.</param>
/// <param name="Report">The report, or null when the row cannot be read as one. The caller reports it: one such row must not hide the rest of its page.</param>
public sealed record StoredContentReport(string Row, ContentReport? Report);
