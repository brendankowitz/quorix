// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.FinancialSkills.Importer.Journal;

/// <summary>A <c>##</c> section of a retrospective: its heading without the hashes, and its text.</summary>
public sealed record RetroSection(string Heading, string Text);
