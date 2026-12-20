// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.FinancialSkills.Importer.Journal;

/// <summary>A file a prediction cites in <c>inputs.files</c>.</summary>
/// <param name="Path">The path as written, relative to the journal root.</param>
/// <param name="Sha256">Lower-case hex SHA-256 of the file's bytes, or null when it could not be read inside the journal.</param>
/// <param name="Problem">Why it was not hashed (missing, outside the journal, through a link that leaves it, unreadable); null when hashed.</param>
public sealed record JournalFileRef(string Path, string? Sha256, string? Problem = null);
