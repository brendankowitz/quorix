// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace Quorix.FinancialSkills.Importer.Journal;

/// <summary>
/// Parses the current list at the top of <c>learnings.md</c>: the first markdown table with Id, Statement and
/// Status columns (and Evidence, the retro ids), as the retro template's learnings table lays it out.
/// Anything after the table is the dated history.
/// </summary>
public static partial class LearningsMarkdown
{
    public static bool Parse(string text, out ImmutableArray<JournalLearning> learnings, out bool hasHistory, [NotNullWhen(false)] out string? reason)
    {
        ArgumentNullException.ThrowIfNull(text);
        string[] lines = text.ReplaceLineEndings("\n").Split('\n');
        learnings = [];
        hasHistory = false;
        for (int i = 0; i + 1 < lines.Length; i++)
        {
            if (!IsRow(lines[i]) || !Separator().IsMatch(lines[i + 1]))
            {
                continue;
            }

            string[] header = Cells(lines[i]);
            int id = Column(header, "id");
            int statement = Column(header, "statement");
            int status = Column(header, "status");
            int evidence = Column(header, "evidence");
            if (id < 0 || statement < 0 || status < 0)
            {
                continue;
            }

            ImmutableArray<JournalLearning>.Builder rows = ImmutableArray.CreateBuilder<JournalLearning>();
            int line = i + 2;
            for (; line < lines.Length && IsRow(lines[line]); line++)
            {
                string[] cells = Cells(lines[line]);
                string Cell(int column) => column >= 0 && column < cells.Length ? cells[column] : string.Empty;
                if (Cell(id).Length == 0)
                {
                    continue;
                }

                rows.Add(new JournalLearning(
                    line + 1,
                    Cell(id),
                    Cell(statement),
                    Cell(status).ToLowerInvariant(),
                    [.. RetroId().Matches(Cell(evidence)).Select(m => m.Value).Distinct(StringComparer.Ordinal)]));
            }

            learnings = rows.ToImmutable();
            hasHistory = lines.Skip(line).Any(l => !string.IsNullOrWhiteSpace(l));
            reason = null;
            return true;
        }

        reason = "Keep the current learnings as a markdown table with Id, Statement, Status and Evidence (retro ids) columns.";
        return false;
    }

    private static bool IsRow(string line) => line.TrimStart().StartsWith('|');

    private static string[] Cells(string line)
    {
        string trimmed = line.Trim();
        trimmed = trimmed.StartsWith('|') ? trimmed[1..] : trimmed;
        trimmed = trimmed.EndsWith('|') ? trimmed[..^1] : trimmed;
        return [.. trimmed.Split('|').Select(c => c.Trim())];
    }

    private static int Column(string[] header, string name) =>
        Array.FindIndex(header, h => h.StartsWith(name, StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex(@"^\s*\|?\s*:?-{3,}")]
    private static partial Regex Separator();

    /// <summary>A retro file stem, <c>&lt;yyyy-mm-dd&gt;-&lt;T or portfolio&gt;</c>, with or without its folder and extension.</summary>
    [GeneratedRegex(@"\d{4}-\d{2}-\d{2}-[A-Za-z0-9][A-Za-z0-9.\-]*?(?=\.md\b|[\s,;)\]]|$)")]
    private static partial Regex RetroId();
}
