// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json.Nodes;
using Quorix.FinancialSkills.Importer.Journal;
using Quorix.FinancialSkills.Importer.Mapping;
using Quorix.FinancialSkills.Importer.Tests.Infrastructure;

namespace Quorix.FinancialSkills.Importer.Tests.Mapping;

/// <summary>Prediction records to theses: the first three rows of the spec's adapter table, and NO-ACTION.</summary>
public sealed class ThesisMappingTests
{
    [Fact]
    public async Task GivenAnEvaluatePrediction_WhenMapped_ThenItIsAThesisWithItsPriceClaimUnchanged()
    {
        // Arrange
        ValueJournal journal = await Journals.FixtureAsync();

        // Act
        PlannedWrite thesis = Journals.Item(Journals.Plan(journal), "thesis:KO-2026-12-18-a1");

        // Assert
        thesis.Status.ShouldBe(PlanStatus.Ready);
        thesis.Path.ShouldBe("/v1/theses");
        JsonObject body = thesis.Body!;
        ((string)body["instrument"]!["market"]!).ShouldBe("NYSE");
        ((string)body["instrument"]!["symbol"]!).ShouldBe("KO");
        ((string)body["action"]!).ShouldBe("buy");
        ((int)body["conviction"]!).ShouldBe(3, "confidence Medium maps to 3");
        ((bool)body["speculative"]!).ShouldBeFalse();
        ((bool)body["disclosures"]!["owner_holds"]!).ShouldBeFalse();
        ((string)body["disclosures"]!["model"]!).ShouldBe("example-model");
        JsonNode claim = body["claims"]![0]!;
        ((string)claim["kind"]!).ShouldBe("claim");
        ((string)claim["metric"]!).ShouldBe("price");
        ((string)claim["op"]!).ShouldBe("ge");
        ((string)claim["target"]!).ShouldBe("72.4");
        ((string)claim["test"]!).ShouldBe("touch");
        ((string)claim["by"]!).ShouldBe("2027-12-18");
        ((int)claim["probability_bps"]!).ShouldBe(6000);
        ((string)claim["text"]!).ShouldStartWith("Price reaches the StockVal base value");
        thesis.ClaimKeys.ShouldBe(["c1", "c2", "c3", "c4", "killCriteria[0]", "killCriteria[1]"]);
        ((string)body["strategy"]!["id"]!).ShouldBe(References.Node("strategy:value"));
        thesis.DependsOn.ShouldBe(["strategy:value"]);
    }

    [Fact]
    public async Task GivenAnEvaluatePrediction_WhenMapped_ThenTheBodyKeepsTheCallTheServerDoesNotRecord()
    {
        // Arrange
        ValueJournal journal = await Journals.FixtureAsync();

        // Act
        JsonObject body = Journals.Item(Journals.Plan(journal), "thesis:KO-2026-12-18-a1").Body!;

        // Assert
        ((string)body["summary"]!).ShouldBe("Illustrative only. NROE persistent above RR; price about 15% below the base value.");
        string text = (string)body["body"]!;
        text.ShouldContain("Imported from financial-skills prediction KO-2026-12-18-a1 (evaluate, action BUY), made 2026-12-18 at price 61.2, SPY 590.1; horizon 365 days; review by 2027-12-18.");
        text.ShouldContain("Risks: Currency headwinds; Share count creep");
        text.ShouldContain("Inputs: stockVal 72.4; apc 0.31; rr 0.10; rating BUY; score 81; confidence Medium; amendmentsUsed 0");
        text.ShouldNotContain("Kill criteria:", customMessage: "kill criteria without k-claims are published as kill claims instead");
    }

    [Fact]
    public async Task GivenAThesisRecord_WhenMapped_ThenKAndSIdsAreKillAndSignpostClaimsAndItIsSpeculative()
    {
        // Arrange
        ValueJournal journal = await Journals.FixtureAsync();

        // Act
        PlannedWrite thesis = Journals.Item(Journals.Plan(journal), "thesis:EXMPL-2026-12-18-t1");

        // Assert
        thesis.Status.ShouldBe(PlanStatus.Ready);
        JsonObject body = thesis.Body!;
        Kinds(body).ShouldBe(["kill", "kill", "kill", "signpost"]);
        ((bool)body["speculative"]!).ShouldBeTrue();
        ((string)body["strategy"]!["id"]!).ShouldBe(References.Node("strategy:speculative"));
        ((string)body["body"]!).ShouldContain("Kill criteria: Cash below 1.2e9", customMessage: "with k-claims the prose kill criteria stay in the body, not as duplicate claims");
        JsonNode price = body["claims"]![2]!;
        ((string)price["metric"]!).ShouldBe("price");
        ((string)price["test"]!).ShouldBe("at", "the record states at");
        ((string)price["target"]!).ShouldBe("38");
    }

    [Fact]
    public async Task GivenAThesisRecord_WhenMapped_ThenTheHorizonEndsTheDayAfterReviewBySoExpiryCoversItsLastDeadline()
    {
        // Arrange
        ValueJournal journal = await Journals.FixtureAsync();

        // Act
        JsonObject body = Journals.Item(Journals.Plan(journal), "thesis:EXMPL-2026-12-18-t1").Body!;

        // Assert: 2026-12-21 to 2027-03-18 is 87 days; one more so the 16:00 New York close on the deadline is inside expiry.
        ((int)body["horizon_days"]!).ShouldBe(88);
    }

    [Fact]
    public async Task GivenKillCriteriaWithoutKillClaims_WhenMapped_ThenEachBecomesATextKillClaimDatedByReviewBy()
    {
        // Arrange
        using TemporaryJournal small = new();
        small.Write("predictions/PEP-2026-12-21-a1.json", """
            {"id": "PEP-2026-12-21-a1", "ticker": "PEP", "madeAt": "2026-12-21", "action": "HOLD", "reviewBy": "2027-06-30",
             "claims": [{"id": "c1", "metric": "price", "op": "ge", "target": 200}],
             "killCriteria": ["Dividend cut", "Volume falls two quarters running"]}
            """);

        // Act
        PlannedWrite pep = Journals.Item(Journals.Plan(await small.ReadAsync(), Journals.Options(market: "NASDAQ")), "thesis:PEP-2026-12-21-a1");

        // Assert
        pep.ClaimKeys.ShouldBe(["c1", "killCriteria[0]", "killCriteria[1]"]);
        JsonNode kill = pep.Body!["claims"]![1]!;
        ((string)kill["kind"]!).ShouldBe("kill");
        ((string)kill["metric"]!).ShouldBe("text");
        ((string)kill["text"]!).ShouldBe("Kill criterion not met: Dividend cut");
        ((string)kill["by"]!).ShouldBe("2027-06-30");
    }

    [Fact]
    public async Task GivenAScreenerRejection_WhenMapped_ThenTheThesisActionIsNoAction()
    {
        // Arrange
        ValueJournal journal = await Journals.FixtureAsync();

        // Act
        PlannedWrite thesis = Journals.Item(Journals.Plan(journal), "thesis:MSFT-2026-12-19-r1");

        // Assert
        thesis.Status.ShouldBe(PlanStatus.Ready);
        ((string)thesis.Body!["action"]!).ShouldBe("no_action");
        ((string)thesis.Body!["instrument"]!["market"]!).ShouldBe("NASDAQ");
        ((int)thesis.Body!["conviction"]!).ShouldBe(2, "confidence Low maps to 2");
        ((string)thesis.Body!["claims"]![0]!["test"]!).ShouldBe("at", "a le price claim defaults to at");
        thesis.Warnings.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("WATCH", "no_action")]
    [InlineData("TRIM", "sell")]
    public async Task GivenAnActionQuorixDoesNotHave_WhenMapped_ThenItIsConvertedWithAWarning(string action, string expected)
    {
        // Arrange
        using TemporaryJournal journal = new();
        journal.Write("predictions/KO-2026-12-21-w1.json", $$"""
            {"id": "KO-2026-12-21-w1", "ticker": "KO", "madeAt": "2026-12-21", "action": "{{action}}", "reviewBy": "2027-03-01",
             "claims": [{"id": "c1", "metric": "price", "op": "ge", "target": 70}]}
            """);

        // Act
        PlannedWrite thesis = Journals.Item(Journals.Plan(await journal.ReadAsync()), "thesis:KO-2026-12-21-w1");

        // Assert
        ((string)thesis.Body!["action"]!).ShouldBe(expected);
        thesis.Warnings.ShouldContain(w => w.Path == "action" && w.Message.StartsWith("Converted:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenClaimsWhoseDeadlineHasPassed_WhenMapped_ThenOnlyTheOpenClaimsArePublishedAndEachDropIsReported()
    {
        // Arrange: the financial-skills retro fixture, made 2026-01-05, imported on 2026-12-21.
        ValueJournal journal = await Journals.FixtureAsync();

        // Act
        PlannedWrite thesis = Journals.Item(Journals.Plan(journal), "thesis:KO-2026-01-05-a1");

        // Assert
        thesis.Status.ShouldBe(PlanStatus.Ready);
        thesis.ClaimKeys.ShouldBe(["c1", "c3", "c4", "c5", "c6"]);
        thesis.Warnings.ShouldContain(w => w.Path == "claims[1]" && w.Message.Contains("2026-06-05", StringComparison.Ordinal) && w.Message.Contains("retroactive", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenEveryDeadlineHasPassed_WhenMapped_ThenTheThesisIsInvalidAndSaysWhy()
    {
        // Arrange
        using TemporaryJournal journal = new();
        journal.Write("predictions/MSFT-2026-06-01-w1.json", """
            {"id": "MSFT-2026-06-01-w1", "ticker": "MSFT", "madeAt": "2026-06-01", "kind": "screen", "action": "WATCH", "reviewBy": "2026-07-10",
             "claims": [{"id": "c1", "text": "Stays above 1", "metric": "price", "op": "ge", "target": 1}]}
            """);

        // Act
        PlannedWrite thesis = Journals.Item(Journals.Plan(await journal.ReadAsync()), "thesis:MSFT-2026-06-01-w1");

        // Assert
        thesis.Status.ShouldBe(PlanStatus.Invalid);
        thesis.Body.ShouldBeNull();
        thesis.Errors.ShouldContain(e => e.Path == "claims" && e.Message.StartsWith("No claim can be published", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenATotalReturnFromAnEarlierCall_WhenMapped_ThenItIsPublishedAsThePriceItImpliesWithTheJournalTest()
    {
        // Arrange
        ValueJournal journal = await Journals.FixtureAsync();

        // Act
        PlannedWrite thesis = Journals.Item(Journals.Plan(journal), "thesis:KO-2026-01-05-a1");

        // Assert: 30% from priceAtCall 60 is 78; a total-return claim is judged at the deadline, so the test stays at.
        JsonNode claim = thesis.Body!["claims"]![1]!;
        ((string)claim["metric"]!).ShouldBe("price");
        ((string)claim["target"]!).ShouldBe("78");
        ((string)claim["op"]!).ShouldBe("ge");
        ((string)claim["test"]!).ShouldBe("at");
        thesis.Warnings.ShouldContain(w => w.Path == "claims[2].metric" && w.Message.Contains("is the price 78", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenReturnClaimsMadeOnTheImportDate_WhenMapped_ThenTheyKeepTheirMetric()
    {
        // Arrange
        using TemporaryJournal journal = new();
        journal.Write("predictions/KO-2026-12-21-a2.json", """
            {"id": "KO-2026-12-21-a2", "ticker": "KO", "madeAt": "2026-12-21", "action": "BUY", "priceAtCall": 61, "reviewBy": "2027-12-20",
             "claims": [
               {"id": "c1", "metric": "totalReturn", "op": "ge", "target": 0.12},
               {"id": "c2", "metric": "excessReturn", "op": "gt", "target": 0}]}
            """);

        // Act
        PlannedWrite thesis = Journals.Item(Journals.Plan(await journal.ReadAsync()), "thesis:KO-2026-12-21-a2");

        // Assert
        JsonArray claims = thesis.Body!["claims"]!.AsArray();
        ((string)claims[0]!["metric"]!).ShouldBe("return");
        ((string)claims[0]!["target"]!).ShouldBe("0.12");
        ((string)claims[1]!["metric"]!).ShouldBe("excess_return");
        thesis.Warnings.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAnExcessReturnOrFundamentalsClaim_WhenMapped_ThenItIsATextClaimForAJuryWithAWarning()
    {
        // Arrange
        ValueJournal journal = await Journals.FixtureAsync();

        // Act
        PlannedWrite thesis = Journals.Item(Journals.Plan(journal), "thesis:KO-2026-12-18-a1");

        // Assert
        JsonArray claims = thesis.Body!["claims"]!.AsArray();
        ((string)claims[1]!["metric"]!).ShouldBe("text");
        claims[1]!["op"].ShouldBeNull();
        ((string)claims[1]!["text"]!).ShouldStartWith("Total return beats SPY");
        ((string)claims[2]!["metric"]!).ShouldBe("text");
        ((string)claims[2]!["text"]!).ShouldStartWith("NROE is above RR");
        thesis.Warnings.ShouldContain(w => w.Path == "claims[1].metric" && w.Message.Contains("excessReturn", StringComparison.Ordinal));
        thesis.Warnings.ShouldContain(w => w.Path == "claims[2].metric" && w.Message.Contains("nroe", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenNoProbabilityModelHoldingsOrMarket_WhenMapped_ThenTheThesisIsInvalidNamingWhatToPass()
    {
        // Arrange
        ValueJournal journal = await Journals.FixtureAsync();
        ImportOptions options = Journals.Options(model: null, probability: null) with { Holdings = null, Markets = new Dictionary<string, string>() };

        // Act
        PlannedWrite thesis = Journals.Item(Journals.Plan(journal, options), "thesis:KO-2026-12-18-a1");

        // Assert
        thesis.Status.ShouldBe(PlanStatus.Invalid);
        string errors = string.Join("\n", thesis.Errors.Select(e => e.Message));
        errors.ShouldContain("--default-probability-bps");
        errors.ShouldContain("--model");
        errors.ShouldContain("--holdings");
        errors.ShouldContain("--market");
    }

    [Fact]
    public async Task GivenTheOwnerHoldsTheTicker_WhenMapped_ThenTheDisclosureSaysSo()
    {
        // Arrange
        ValueJournal journal = await Journals.FixtureAsync();

        // Act
        ImportPlan plan = Journals.Plan(journal, Journals.Options(holdings: new HashSet<string>(StringComparer.Ordinal) { "KO" }));

        // Assert
        ((bool)Journals.Item(plan, "thesis:KO-2026-12-18-a1").Body!["disclosures"]!["owner_holds"]!).ShouldBeTrue();
        ((bool)Journals.Item(plan, "thesis:MSFT-2026-12-19-r1").Body!["disclosures"]!["owner_holds"]!).ShouldBeFalse();
    }

    [Fact]
    public async Task GivenMoreThanEightClaims_WhenMapped_ThenTheRestAreReportedNotSent()
    {
        // Arrange
        string claims = string.Join(",", Enumerable.Range(1, 10).Select(i => $$"""{"id": "c{{i}}", "metric": "price", "op": "ge", "target": {{60 + i}}}"""));
        using TemporaryJournal journal = new();
        journal.Write("predictions/KO-2026-12-21-m1.json", $$"""
            {"id": "KO-2026-12-21-m1", "ticker": "KO", "madeAt": "2026-12-21", "action": "BUY", "reviewBy": "2027-06-01", "claims": [{{claims}}]}
            """);

        // Act
        PlannedWrite thesis = Journals.Item(Journals.Plan(await journal.ReadAsync()), "thesis:KO-2026-12-21-m1");

        // Assert
        thesis.ClaimKeys.Length.ShouldBe(8);
        thesis.Warnings.Count(w => w.Message.Contains("8 claims per thesis", StringComparison.Ordinal)).ShouldBe(2);
    }

    [Fact]
    public async Task GivenAnExistingStrategyInTheOptions_WhenMapped_ThenThesesDeclareItAndNoStrategyIsPublished()
    {
        // Arrange
        ValueJournal journal = await Journals.FixtureAsync();
        ImportOptions options = Journals.Options(strategies: new Dictionary<string, StrategyVersion> { ["value"] = new("st_01J9Z3K4M5N6P", 2) });

        // Act
        ImportPlan plan = Journals.Plan(journal, options);

        // Assert
        plan.Items.ShouldNotContain(i => i.Key == "strategy:value");
        plan.Items.ShouldContain(i => i.Key == "strategy:speculative", "the speculative thesis still needs its own");
        PlannedWrite thesis = Journals.Item(plan, "thesis:KO-2026-12-18-a1");
        ((string)thesis.Body!["strategy"]!["id"]!).ShouldBe("st_01J9Z3K4M5N6P");
        ((int)thesis.Body!["strategy"]!["version"]!).ShouldBe(2);
        thesis.DependsOn.ShouldBeEmpty();
    }

    private static string[] Kinds(JsonObject body) => [.. body["claims"]!.AsArray().Select(c => (string)c!["kind"]!)];
}
