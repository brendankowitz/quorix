// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.FinancialSkills.Importer.Journal;

/// <summary>
/// One entry of <c>&lt;T&gt;.amendments.json</c>: a reported figure the agent added by hand, with its source and date.
/// A null <paramref name="Value"/> blanks a bad fetched value.
/// </summary>
public sealed record JournalAmendment(string File, int Index, string Ticker, string FiscalYear, string Field, decimal? Value, string Source, DateOnly Date, string? Note);
