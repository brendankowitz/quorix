// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.FinancialSkills.Importer.Journal;
using Quorix.FinancialSkills.Importer.Mapping;
using Quorix.FinancialSkills.Importer.Tests.Infrastructure;

namespace Quorix.FinancialSkills.Importer.Tests.Journal;

/// <summary>Reading a value-journal: malformed files, unknown fields and the parts with no Quorix object are reported, not dropped.</summary>
public sealed class JournalReaderTests
{
    [Fact]
    public async Task GivenAMalformedPredictionFile_WhenRead_ThenItIsReportedAndEveryOtherFileStillMaps()
    {
        // Arrange and act
        ValueJournal journal = await Journals.FixtureAsync();
        ImportPlan plan = Journals.Plan(journal);

        // Assert
        UnreadableFile broken = journal.Unreadable.ShouldHaveSingleItem();
        broken.File.ShouldBe("predictions/BROKEN-2026-12-18-x1.json");
        broken.Reason.ShouldContain("Not valid JSON");
        PlannedWrite item = Journals.Item(plan, "file:predictions/BROKEN-2026-12-18-x1.json");
        item.Status.ShouldBe(PlanStatus.Invalid);
        journal.Predictions.Select(p => p.Id).ShouldBe(["EXMPL-2026-12-18-t1", "KO-2026-01-05-a1", "KO-2026-12-18-a1", "MSFT-2026-12-19-r1"]);
    }

    [Theory]
    [InlineData("""{"ticker": "KO", "madeAt": "2026-12-21"}""", "id")]
    [InlineData("""{"id": "KO-2026-12-21-a1", "madeAt": "2026-12-21"}""", "ticker")]
    [InlineData("""{"id": "KO-2026-12-21-a1", "ticker": "KO", "madeAt": "December"}""", "madeAt")]
    [InlineData("""["not", "an", "object"]""", "")]
    public async Task GivenAPredictionWithoutItsIdentity_WhenRead_ThenTheFileIsUnreadableNamingTheField(string json, string field)
    {
        // Arrange
        using TemporaryJournal temporary = new();
        temporary.Write("predictions/KO-2026-12-21-a1.json", json);

        // Act
        ValueJournal journal = await temporary.ReadAsync();

        // Assert
        journal.Predictions.ShouldBeEmpty();
        journal.Unreadable.ShouldHaveSingleItem().Path.ShouldBe(field);
    }

    [Fact]
    public async Task GivenFieldsOutsideTheFormatOrOfTheWrongType_WhenRead_ThenEachIsAWarningWithItsPath()
    {
        // Arrange
        using TemporaryJournal temporary = new();
        temporary.Write("predictions/KO-2026-12-21-a1.json", """
            {"id": "KO-2026-12-21-a1", "ticker": "KO", "madeAt": "2026-12-21", "action": "BUY", "reviewBy": "2027-03-01", "mood": "upbeat",
             "priceAtCall": "sixty",
             "claims": [{"id": "c1", "metric": "price", "op": "ge", "target": 70, "confidence": 0.7}, 42]}
            """);

        // Act
        PlannedWrite thesis = Journals.Item(Journals.Plan(await temporary.ReadAsync()), "thesis:KO-2026-12-21-a1");

        // Assert
        thesis.Warnings.Select(w => w.Path).ShouldBe(["mood", "priceAtCall", "claims[0].confidence", "claims[1]"], ignoreOrder: true);
        thesis.Status.ShouldBe(PlanStatus.Invalid, "a claim that cannot be read is not dropped: the thesis would publish less than the record says");
        thesis.Errors.Select(e => e.Path).ShouldBe(["claims[1].metric"]);
        thesis.Warnings.ShouldAllBe(w => w.File == "predictions/KO-2026-12-21-a1.json");
    }

    [Fact]
    public async Task GivenJournalPartsWithNoQuorixObject_WhenRead_ThenEachIsNamedAsNotImported()
    {
        // Arrange and act
        ValueJournal journal = await Journals.FixtureAsync();

        // Assert
        journal.Warnings.Where(w => w.Message.StartsWith("Not imported:", StringComparison.Ordinal)).Select(w => w.File)
            .ShouldBe(["INDEX.md", "ledger.jsonl", "reports", "theses", "predictions/invalid", "learnings.md", "fundamentals/EXMPL.amendments.json", "fundamentals/KO.amendments.json"], ignoreOrder: true);
    }

    [Fact]
    public async Task GivenARetroFromTheTemplate_WhenRead_ThenItsReviewedPredictionsQualitiesAndSectionsAreParsed()
    {
        // Arrange and act
        ValueJournal journal = await Journals.FixtureAsync();

        // Assert
        JournalRetro retro = journal.Retros.ShouldHaveSingleItem();
        retro.Stem.ShouldBe("2026-07-01-KO");
        retro.Date.ShouldBe(new DateOnly(2026, 7, 1));
        retro.Subject.ShouldBe("KO");
        retro.PredictionIds.ShouldBe(["KO-2026-01-05-a1"]);
        retro.Sections.Select(s => s.Heading).ShouldBe(["", "1. What we predicted and what happened", "2. Claims", "3. Attribution", "4. What worked and what did not", "5. Learnings", "Bias check"]);
    }

    [Fact]
    public async Task GivenAnUnfilledTemplateRetro_WhenMapped_ThenItIsInvalidAskingForTheQualities()
    {
        // Arrange
        using TemporaryJournal temporary = new();
        temporary.Write("retros/2027-01-20-KO.md", """
            # Retrospective: KO (2027-01-20)

            Predictions reviewed: KO-2026-12-21-a1

            ## 3. Attribution

            - Luck or process? Decision quality (judged on what was known then): <good / mixed / poor>. Outcome quality: <good / mixed / poor>.
            """);
        Dictionary<string, PublishedItem> published = new()
        {
            ["thesis:KO-2026-12-21-a1"] = new PublishedItem("th_01J9Z3K4M5N6P", 1, Journals.Now, new Dictionary<string, string> { ["c1"] = "cl_01J9Z3K4M5N6A" }),
        };

        // Act
        PlannedWrite retro = Journals.Item(Journals.Plan(await temporary.ReadAsync(), published: published), "retro:2027-01-20-KO:KO-2026-12-21-a1");

        // Assert
        retro.Status.ShouldBe(PlanStatus.Invalid);
        retro.Errors.Select(e => e.Message).ShouldBe(
            [
                "Write \"Decision quality: good\", \"mixed\" or \"poor\"; Quorix requires it.",
                "Write \"Outcome quality: good\", \"mixed\" or \"poor\"; Quorix requires it.",
                "The Claims table names none of the claims the Quorix thesis for KO-2026-12-21-a1 published; a Quorix retrospective tests at least one, so list them by id.",
            ]);
    }

    [Fact]
    public async Task GivenLearningsMarkdown_WhenRead_ThenTheCurrentTableIsReadAndTheEvidenceIsRetroStems()
    {
        // Arrange and act
        ValueJournal journal = await Journals.FixtureAsync();

        // Assert
        journal.Learnings.Select(l => (l.Id, l.Status)).ShouldBe([("L1", "adopted"), ("L2", "retired"), ("L3", "hypothesis")]);
        journal.Learnings[0].RetroIds.ShouldBe(["2026-07-01-KO", "2026-08-01-PEP", "2026-09-01-CL"]);
        journal.Warnings.ShouldContain(w => w.File == "learnings.md" && w.Path == "history");
    }

    [Fact]
    public async Task GivenLearningsMarkdownWithoutATable_WhenRead_ThenTheFileIsUnreadable()
    {
        // Arrange
        using TemporaryJournal temporary = new();
        temporary.Write("learnings.md", "# Learnings\n\n- L1: raise RR for staples (hypothesis)\n");

        // Act
        ValueJournal journal = await temporary.ReadAsync();

        // Assert
        journal.Unreadable.ShouldHaveSingleItem().Kind.ShouldBe("learnings");
    }

    [Fact]
    public async Task GivenAMissingFolder_WhenRead_ThenItThrowsNamingIt()
    {
        // Act and assert
        await Should.ThrowAsync<DirectoryNotFoundException>(() => JournalReader.ReadAsync(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), TestContext.Current.CancellationToken));
    }
}
