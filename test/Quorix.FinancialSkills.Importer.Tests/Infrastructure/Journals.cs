// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.FinancialSkills.Importer.Journal;
using Quorix.FinancialSkills.Importer.Mapping;

namespace Quorix.FinancialSkills.Importer.Tests.Infrastructure;

/// <summary>Fixture journals and the options the tests import them with.</summary>
public static class Journals
{
    /// <summary>The import date every test uses, so fixture deadlines never drift into the past.</summary>
    public static readonly DateOnly Today = new(2026, 12, 21);

    /// <summary>15:00 UTC on <see cref="Today"/>, a US trading day before the close.</summary>
    public static readonly DateTimeOffset Now = new(2026, 12, 21, 15, 0, 0, TimeSpan.Zero);

    public static string Fixture => Path.Combine(AppContext.BaseDirectory, "Fixtures", "journal");

    public static ImportOptions Options(
        string? market = null,
        string? model = "example-model",
        IReadOnlySet<string>? holdings = null,
        int? probability = 6000,
        int? conviction = 3,
        IReadOnlyDictionary<string, LearningMapping>? learnings = null,
        IReadOnlyDictionary<string, StrategyVersion>? strategies = null,
        DateTimeOffset? now = null,
        int? killProbability = 1500,
        bool linksAsLeads = false) =>
        new(
            now ?? Now,
            market,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["KO"] = "NYSE", ["MSFT"] = "NASDAQ", ["EXMPL"] = "NASDAQ" },
            model,
            holdings ?? new HashSet<string>(StringComparer.Ordinal),
            probability,
            killProbability,
            conviction,
            strategies ?? new Dictionary<string, StrategyVersion>(),
            learnings ?? new Dictionary<string, LearningMapping>(),
            linksAsLeads);

    public static Task<ValueJournal> FixtureAsync() => JournalReader.ReadAsync(Fixture, TestContext.Current.CancellationToken);

    /// <summary>A copy of the fixture journal in a new temporary folder, which the caller deletes.</summary>
    public static TemporaryJournal CopyOfFixture()
    {
        TemporaryJournal journal = new();
        foreach (string file in Directory.EnumerateFiles(Fixture, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(journal.Root, Path.GetRelativePath(Fixture, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        return journal;
    }

    public static ImportPlan Plan(ValueJournal journal, ImportOptions? options = null, IReadOnlyDictionary<string, PublishedItem>? published = null) =>
        JournalMapper.Map(journal, options ?? Options(), published ?? new Dictionary<string, PublishedItem>());

    /// <summary>The one planned write with <paramref name="key"/>.</summary>
    public static PlannedWrite Item(ImportPlan plan, string key) => plan.Items.Single(i => i.Key == key);
}
