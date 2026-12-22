// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.RegularExpressions;

namespace Quorix.Application.Tests;

/// <summary>Every <c>LoggerMessage</c> in <c>src</c> uses its own event ID. The scan reads source, so build order does not matter.</summary>
public sealed partial class LoggerEventIdTests
{
    [Fact]
    public void GivenEveryLoggerMessage_WhenEventIdsAreCompared_ThenNoTwoMethodsShareAnId()
    {
        string root = Root();
        Dictionary<int, string> seen = [];
        List<string> duplicates = [];
        List<string> unreadable = [];
        int found = 0;
        foreach (string path in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            if (path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                || path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                continue;
            }

            string text = File.ReadAllText(path);
            string relative = Path.GetRelativePath(root, path);
            int starts = 0;
            for (int at = 0; (at = text.IndexOf("LoggerMessage(", at, StringComparison.Ordinal)) >= 0; at += "LoggerMessage(".Length)
            {
                starts++;
            }

            MatchCollection attributes = LoggerMessage().Matches(text);
            if (attributes.Count != starts)
            {
                unreadable.Add($"{relative}: {starts} LoggerMessage( and {attributes.Count} attributes the scan can read");
            }

            foreach (Match attribute in attributes)
            {
                found++;
                Match id = EventId().Match(attribute.Value);
                if (!id.Success)
                {
                    unreadable.Add(relative);
                    continue;
                }

                int eventId = int.Parse(id.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                if (seen.TryGetValue(eventId, out string? other))
                {
                    duplicates.Add($"{eventId}: {other} and {relative}");
                }
                else
                {
                    seen[eventId] = relative;
                }
            }
        }

        found.ShouldBeGreaterThan(0);
        unreadable.ShouldBeEmpty();
        duplicates.ShouldBeEmpty();
    }

    private static string Root()
    {
        string? directory = AppContext.BaseDirectory;
        while (directory is not null && !File.Exists(Path.Combine(directory, "Quorix.slnx")))
        {
            directory = Directory.GetParent(directory)?.FullName;
        }

        return directory ?? throw new InvalidOperationException("Quorix.slnx was not found above the test output.");
    }

    [GeneratedRegex(@"\[LoggerMessage\((?:[^\[\]]|\[[^\[\]]*\])*\)\]", RegexOptions.CultureInvariant)]
    private static partial Regex LoggerMessage();

    [GeneratedRegex(@"EventId\s*=\s*(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex EventId();
}
