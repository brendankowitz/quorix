// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.FinancialSkills.Importer.Journal;

/// <summary>
/// Something in the journal that was not carried over unchanged: a field the importer could not map, a value it
/// converted, or a file it could not read. Every one is reported; nothing is dropped silently.
/// </summary>
/// <param name="File">The journal file, relative to the journal root with forward slashes.</param>
/// <param name="Path">Where in the file: a JSON path such as <c>claims[2].metric</c>, a markdown section, or empty for the whole file.</param>
/// <param name="Message">What happened and, for an error, what to do.</param>
public sealed record ImportWarning(string File, string Path, string Message);
