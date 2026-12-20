// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.FinancialSkills.Importer.Journal;

/// <summary>A journal file that could not be read as its kind: malformed JSON, a missing identity field, an unparseable name.</summary>
/// <param name="File">Path relative to the journal root.</param>
/// <param name="Kind">What the file should have been: <c>prediction</c>, <c>retrospective</c>, <c>amendments</c> or <c>learnings</c>.</param>
/// <param name="Path">Where in the file the problem is; empty for the whole file.</param>
/// <param name="Reason">What is wrong and what to do.</param>
public sealed record UnreadableFile(string File, string Kind, string Path, string Reason);
