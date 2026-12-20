// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Quorix.FinancialSkills.Importer.Journal;
using Quorix.FinancialSkills.Importer.Mapping;
using Quorix.FinancialSkills.Importer.Tests.Infrastructure;

namespace Quorix.FinancialSkills.Importer.Tests.Mapping;

/// <summary><c>&lt;T&gt;.amendments.json</c> to evidence with source and date, and cited files to hashed dataset evidence.</summary>
public sealed class EvidenceMappingTests
{
    [Fact]
    public async Task GivenAnAmendmentDatedBeforeTheCall_WhenMapped_ThenTheThesisCitesItWithSourceAndDate()
    {
        // Arrange
        ValueJournal journal = await Journals.FixtureAsync();

        // Act
        JsonArray evidence = Journals.Item(Journals.Plan(journal), "thesis:KO-2026-12-18-a1").Body!["evidence"]!.AsArray();

        // Assert
        JsonNode amendment = evidence.Single(e => (string)e!["kind"]! == "metric")!;
        ((string)amendment["ref"]!).ShouldBe("KO FY2025 unusualItems = -2; source: KO 10-K FY2025 note 7 (illustrative); dated 2026-12-01");
    }

    [Fact]
    public async Task GivenAnAmendmentDatedAfterEveryCallOnItsTicker_WhenMapped_ThenItIsReportedNotCited()
    {
        // Arrange
        ValueJournal journal = await Journals.FixtureAsync();

        // Act
        ImportPlan plan = Journals.Plan(journal);

        // Assert: the 2026-12-20 buyback figure was not known on 2026-12-18; citing it would be hindsight.
        plan.Warnings.ShouldContain(w => w.File == "fundamentals/KO.amendments.json" && w.Path == "amendments[1]" && w.Message.Contains("hindsight", StringComparison.Ordinal));
        Journals.Item(plan, "thesis:KO-2026-12-18-a1").Body!["evidence"]!.AsArray()
            .ShouldNotContain(e => ((string)e!["ref"]!).Contains("buybacks", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenABlankingAmendment_WhenMapped_ThenTheEvidenceSaysTheValueWasBlankedAndKeepsItsNote()
    {
        // Arrange
        ValueJournal journal = await Journals.FixtureAsync();

        // Act
        JsonArray evidence = Journals.Item(Journals.Plan(journal), "thesis:EXMPL-2026-12-18-t1").Body!["evidence"]!.AsArray();

        // Assert
        JsonNode blanked = evidence.Single(e => ((string)e!["ref"]!).Contains("buybacks", StringComparison.Ordinal))!;
        ((string)blanked["ref"]!).ShouldStartWith("EXMPL FY2024 buybacks = blanked (null); source: EXMPL 10-K FY2024 cash flow statement");
        ((string)blanked["note"]!).ShouldBe("null blanks a bad value");
    }

    [Fact]
    public async Task GivenCitedInputFiles_WhenMapped_ThenEachExistingFileIsDatasetEvidenceByHashAndAMissingOneIsReported()
    {
        // Arrange
        ValueJournal journal = await Journals.FixtureAsync();
        string expected = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(Journals.Fixture, "theses", "EXMPL-2026-12-18.md"), TestContext.Current.CancellationToken)));

        // Act
        PlannedWrite thesis = Journals.Item(Journals.Plan(journal), "thesis:EXMPL-2026-12-18-t1");

        // Assert
        JsonNode dataset = thesis.Body!["evidence"]![0]!;
        ((string)dataset["kind"]!).ShouldBe("dataset");
        ((string)dataset["ref"]!).ShouldBe("sha256:" + expected);
        ((string)dataset["note"]!).ShouldBe("theses/EXMPL-2026-12-18.md");
        thesis.Warnings.ShouldContain(w => w.Path == "inputs.files[1]" && w.Message.Contains("missing", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenAFileOutsideTheJournal_WhenRead_ThenItIsNeitherHashedNorCited()
    {
        // Arrange
        using TemporaryJournal journal = new();
        journal.Write("predictions/KO-2026-12-21-f1.json", """
            {"id": "KO-2026-12-21-f1", "ticker": "KO", "madeAt": "2026-12-21", "action": "BUY", "reviewBy": "2027-03-01",
             "claims": [{"id": "c1", "metric": "price", "op": "ge", "target": 70}],
             "inputs": {"files": ["../../../../../../etc/hostname"]}}
            """);

        // Act
        PlannedWrite thesis = Journals.Item(Journals.Plan(await journal.ReadAsync()), "thesis:KO-2026-12-21-f1");

        // Assert
        thesis.Body!["evidence"].ShouldBeNull();
        thesis.Warnings.ShouldContain(w => w.Path == "inputs.files[0]" && w.Message.Contains("outside the journal", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenASpeculativeThesisWithNothingToCite_WhenMapped_ThenItIsInvalidBecauseQuorixNeedsItsBaseRate()
    {
        // Arrange
        using TemporaryJournal journal = new();
        journal.Write("predictions/NEWCO-2026-12-21-t1.json", """
            {"id": "NEWCO-2026-12-21-t1", "ticker": "NEWCO", "madeAt": "2026-12-21", "kind": "thesis", "action": "WATCH", "reviewBy": "2027-03-01",
             "claims": [{"id": "k1", "metric": "text", "text": "Kill criterion not met: no rescue financing", "by": "2027-03-01"}]}
            """);

        // Act
        PlannedWrite thesis = Journals.Item(Journals.Plan(await journal.ReadAsync(), Journals.Options(market: "NASDAQ")), "thesis:NEWCO-2026-12-21-t1");

        // Assert
        thesis.Status.ShouldBe(PlanStatus.Invalid);
        thesis.Errors.ShouldContain(e => e.Message.Contains("base rate", StringComparison.Ordinal));
    }
}
