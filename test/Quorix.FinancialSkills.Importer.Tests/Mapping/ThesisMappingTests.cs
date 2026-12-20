// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using System.Text.Json.Nodes;
using Quorix.FinancialSkills.Importer.Journal;
using Quorix.FinancialSkills.Importer.Mapping;
using Quorix.FinancialSkills.Importer.Tests.Infrastructure;

namespace Quorix.FinancialSkills.Importer.Tests.Mapping;

/// <summary>
/// Prediction records to theses: the first three rows of the spec's adapter table, and NO-ACTION. A claim is
/// published only with the journal's meaning; a record that cannot be mapped exactly is refused.
/// </summary>
public sealed class ThesisMappingTests
{
    [Fact]
    public async Task GivenAnEvaluatePredictionFromAnEarlierDay_WhenMapped_ThenItsTouchClaimIsStatedForAJuryWithTheJournalWindow()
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
        // The journal counts closes from the call on 2026-12-18; Quorix would count them from its entry close.
        JsonNode claim = body["claims"]![0]!;
        ((string)claim["kind"]!).ShouldBe("claim");
        ((string)claim["metric"]!).ShouldBe("text");
        claim["op"].ShouldBeNull();
        ((string)claim["by"]!).ShouldBe("2027-12-18");
        ((int)claim["probability_bps"]!).ShouldBe(6000);
        ((string)claim["text"]!).ShouldBe("Price reaches the StockVal base value of 72.4 at some close by reviewBy (decided on: some KO close from 2026-12-18 through 2027-12-18 >= 72.4)");
        thesis.Warnings.ShouldContain(w => w.Path == "claims[0].test" && w.Message.StartsWith("Converted:", StringComparison.Ordinal));
        ((int)body["claims"]![4]!["probability_bps"]!).ShouldBe(1500, "a kill claim carries the stated probability of the breach");
        thesis.ClaimKeys.ShouldBe(["c1", "c2", "c3", "c4", "killCriteria[0]", "killCriteria[1]"]);
        ((string)body["strategy"]!["id"]!).ShouldBe(References.Node("strategy:value"));
        thesis.DependsOn.ShouldBe(["strategy:value"]);
    }

    [Fact]
    public async Task GivenATouchClaimMadeOnTheImportDayBeforeTheClose_WhenMapped_ThenItIsMechanicalBecauseTheWindowsMatch()
    {
        // Arrange: imported at 10:00 New York time, so Quorix's entry close is that day's close, as the journal's.
        using TemporaryJournal journal = new TemporaryJournal().Write("predictions/KO-2026-12-21-a1.json", """
            {"id": "KO-2026-12-21-a1", "ticker": "KO", "madeAt": "2026-12-21", "action": "BUY", "reviewBy": "2027-06-01",
             "claims": [{"id": "c1", "text": "Reaches 75", "metric": "price", "op": "ge", "target": 75}]}
            """);

        // Act
        PlannedWrite thesis = Journals.Item(Journals.Plan(await journal.ReadAsync()), "thesis:KO-2026-12-21-a1");

        // Assert
        JsonNode claim = thesis.Body!["claims"]![0]!;
        ((string)claim["metric"]!).ShouldBe("price");
        ((string)claim["op"]!).ShouldBe("ge");
        ((string)claim["target"]!).ShouldBe("75");
        ((string)claim["test"]!).ShouldBe("touch");
        ((string)claim["text"]!).ShouldBe("Reaches 75");
        thesis.Warnings.ShouldBeEmpty();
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
    public async Task GivenAThesisRecord_WhenMapped_ThenKillClaimsStateTheBreachAndItIsSpeculative()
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
        JsonArray claims = body["claims"]!.AsArray();

        // k3 survives while the last close is at or above 38; the breach Quorix scores is a last close below 38.
        JsonNode price = claims[2]!;
        ((string)price["metric"]!).ShouldBe("price");
        ((string)price["test"]!).ShouldBe("at", "the record states at");
        ((string)price["op"]!).ShouldBe("lt");
        ((string)price["target"]!).ShouldBe("38");
        ((string)claims[0]!["text"]!).ShouldBe("Breach of kill criterion k1: cash < 1200000000 in the latest fiscal year ending after 2026-12-18 and on or before 2027-03-18");
        ((string)claims[1]!["text"]!).ShouldStartWith("Breach of kill criterion k2: this did not hold: no equity raise priced below the 38.00 IPO price");
        ((string)claims[3]!["text"]!).ShouldStartWith("Signpost: Q4 revenue growth", customMessage: "a signpost is supported when reached, as in the journal");
        claims.Take(3).ShouldAllBe(c => (int)c!["probability_bps"]! == 1500);
    }

    [Theory]
    [InlineData("ge", "touch", "Breach of kill criterion k1: no KO close from 2026-12-21 through 2027-06-01 >= 50")]
    [InlineData("eq", "at", "Breach of kill criterion k1: the last KO close on or before 2027-06-01 != 50")]
    public async Task GivenAKillClaimWithNoMechanicalNegation_WhenMapped_ThenItsBreachIsStatedForAJury(string op, string test, string expected)
    {
        // Arrange
        using TemporaryJournal journal = new TemporaryJournal().Write("predictions/KO-2026-12-21-k1.json", $$"""
            {"id": "KO-2026-12-21-k1", "ticker": "KO", "madeAt": "2026-12-21", "action": "HOLD", "reviewBy": "2027-06-01",
             "claims": [{"id": "k1", "metric": "price", "op": "{{op}}", "target": 50, "test": "{{test}}"}]}
            """);

        // Act
        PlannedWrite thesis = Journals.Item(Journals.Plan(await journal.ReadAsync()), "thesis:KO-2026-12-21-k1");

        // Assert
        JsonNode kill = thesis.Body!["claims"]![0]!;
        ((string)kill["kind"]!).ShouldBe("kill");
        ((string)kill["metric"]!).ShouldBe("text");
        ((string)kill["text"]!).ShouldBe(expected);
    }

    [Fact]
    public async Task GivenKillClaimsThatDoNotMatchTheKillCriteria_WhenMapped_ThenTheRecordIsRefusedRatherThanDropAnyCriterion()
    {
        // Arrange: two criteria, one kill claim.
        using TemporaryJournal journal = new TemporaryJournal().Write("predictions/KO-2026-12-21-k2.json", """
            {"id": "KO-2026-12-21-k2", "ticker": "KO", "madeAt": "2026-12-21", "action": "HOLD", "reviewBy": "2027-06-01",
             "claims": [{"id": "k1", "metric": "price", "op": "ge", "target": 50, "test": "at"}],
             "killCriteria": ["Price below 50 at expiry", "Dividend cut"]}
            """);

        // Act
        PlannedWrite thesis = Journals.Item(Journals.Plan(await journal.ReadAsync()), "thesis:KO-2026-12-21-k2");

        // Assert
        thesis.Status.ShouldBe(PlanStatus.Invalid);
        thesis.Errors.ShouldContain(e => e.Path == "killCriteria" && e.Message.Contains("2 criteria", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenAThesisRecord_WhenMapped_ThenTheHorizonEndsTheDayAfterReviewBySoExpiryCoversItsLastDeadline()
    {
        // Arrange
        ValueJournal journal = await Journals.FixtureAsync();

        // Act
        JsonObject body = Journals.Item(Journals.Plan(journal), "thesis:EXMPL-2026-12-18-t1").Body!;

        // Assert: from 15:00 UTC on 2026-12-21 to the 16:00 New York close on 2027-03-18 (20:00 UTC) is 87 days and 5 hours.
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
        ((string)kill["text"]!).ShouldBe("Kill criterion met by 2027-06-30: Dividend cut", "the prose names the breach, which a supported kill claim means on Quorix");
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
        // Arrange
        using TemporaryJournal journal = new TemporaryJournal().Write("predictions/KO-2026-06-01-a1.json", """
            {"id": "KO-2026-06-01-a1", "ticker": "KO", "madeAt": "2026-06-01", "action": "BUY", "reviewBy": "2027-03-01",
             "claims": [{"id": "c1", "metric": "price", "op": "ge", "target": 80, "by": "2026-06-05"},
                        {"id": "c2", "metric": "price", "op": "le", "target": 100, "test": "at"}]}
            """);

        // Act
        PlannedWrite thesis = Journals.Item(Journals.Plan(await journal.ReadAsync()), "thesis:KO-2026-06-01-a1");

        // Assert
        thesis.Status.ShouldBe(PlanStatus.Ready);
        thesis.ClaimKeys.ShouldBe(["c2"]);
        thesis.Warnings.ShouldContain(w => w.Path == "claims[0]" && w.Message.StartsWith("Not imported: its deadline 2026-06-05 resolves at or before the entry close", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenAnOpenClaimThatCannotBeRead_WhenMapped_ThenTheRecordIsRefusedNotPublishedWithoutIt()
    {
        // Arrange: the financial-skills retro fixture, whose c6 has no target.
        ValueJournal journal = await Journals.FixtureAsync();

        // Act
        PlannedWrite thesis = Journals.Item(Journals.Plan(journal), "thesis:KO-2026-01-05-a1");

        // Assert
        thesis.Status.ShouldBe(PlanStatus.Invalid);
        thesis.Errors.ShouldContain(e => e.Path == "claims[5].target");
    }

    [Theory]
    [InlineData("2026-12-18T22:00:00Z", "2026-12-20")] // Friday after the close: a Sunday deadline resolves at Friday's close.
    [InlineData("2026-12-21T15:00:00Z", "2026-12-21")] // A deadline on the entry close itself.
    [InlineData("2026-12-21T20:50:00Z", "2026-12-22")] // Ten minutes before the close: the request may land after it.
    public async Task GivenAClaimWhoseMarketDeadlineIsNotAfterTheEntryClose_WhenMapped_ThenItIsLeftOutBeforeTheServerRefusesTheThesis(string now, string by)
    {
        // Arrange
        using TemporaryJournal journal = new TemporaryJournal().Write("predictions/KO-2026-12-18-d1.json", $$"""
            {"id": "KO-2026-12-18-d1", "ticker": "KO", "madeAt": "2026-12-18", "action": "BUY", "reviewBy": "2027-06-01",
             "claims": [{"id": "c1", "metric": "price", "op": "le", "target": 90, "by": "{{by}}"},
                        {"id": "c2", "metric": "price", "op": "le", "target": 100, "test": "at"}]}
            """);

        // Act
        PlannedWrite thesis = Journals.Item(Journals.Plan(await journal.ReadAsync(), Journals.Options(now: DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture))), "thesis:KO-2026-12-18-d1");

        // Assert
        thesis.Status.ShouldBe(PlanStatus.Ready);
        thesis.ClaimKeys.ShouldBe(["c2"]);
        thesis.Warnings.ShouldContain(w => w.Path == "claims[0]" && w.Message.Contains("entry close", StringComparison.Ordinal));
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

    [Theory]
    [InlineData("2026-06-01")]
    [InlineData("2026-12-21")]
    public async Task GivenATotalReturn_WhenMapped_ThenItIsThePriceItImpliesFromPriceAtCallOnAnyDay(string madeAt)
    {
        // Arrange: same-day too, because the call's price is not Quorix's entry price.
        using TemporaryJournal journal = new TemporaryJournal().Write("predictions/KO-r1.json", $$"""
            {"id": "KO-2026-06-01-r1", "ticker": "KO", "madeAt": "{{madeAt}}", "action": "BUY", "priceAtCall": 60, "reviewBy": "2027-03-01",
             "claims": [{"id": "c1", "text": "Total return of 30%", "metric": "totalReturn", "op": "ge", "target": 0.3}]}
            """);

        // Act
        PlannedWrite thesis = Journals.Item(Journals.Plan(await journal.ReadAsync()), "thesis:KO-2026-06-01-r1");

        // Assert: 30% from 60 is 78, judged at the last close on or before the deadline.
        JsonNode claim = thesis.Body!["claims"]![0]!;
        ((string)claim["metric"]!).ShouldBe("price");
        ((string)claim["target"]!).ShouldBe("78");
        ((string)claim["op"]!).ShouldBe("ge");
        ((string)claim["test"]!).ShouldBe("at");
        thesis.Warnings.ShouldContain(w => w.Path == "claims[0].metric" && w.Message.Contains("is the price 78", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenATotalReturnWhosePriceNeedsMoreThanSixDecimals_WhenMapped_ThenTheRecordIsRefusedNotRounded()
    {
        // Arrange: 61.2 x 1.123456 = 68.7555072; rounding to 68.755507 would let a close of 68.755507 pass.
        using TemporaryJournal journal = new TemporaryJournal().Write("predictions/KO-r2.json", """
            {"id": "KO-2026-12-21-r2", "ticker": "KO", "madeAt": "2026-12-21", "action": "BUY", "priceAtCall": 61.2, "reviewBy": "2027-03-01",
             "claims": [{"id": "c1", "metric": "totalReturn", "op": "ge", "target": 0.123456}]}
            """);

        // Act
        PlannedWrite thesis = Journals.Item(Journals.Plan(await journal.ReadAsync()), "thesis:KO-2026-12-21-r2");

        // Assert
        thesis.Status.ShouldBe(PlanStatus.Invalid);
        thesis.Errors.ShouldContain(e => e.Path == "claims[0].target" && e.Message.Contains("68.7555072", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenAnExcessReturnMadeOnTheImportDay_WhenMapped_ThenItIsStatedForAJuryWithTheCallsBaselines()
    {
        // Arrange
        using TemporaryJournal journal = new TemporaryJournal().Write("predictions/KO-2026-12-21-a2.json", """
            {"id": "KO-2026-12-21-a2", "ticker": "KO", "madeAt": "2026-12-21", "action": "BUY", "priceAtCall": 61, "benchmark": "SPY", "benchmarkAtCall": 600, "reviewBy": "2027-12-20",
             "claims": [{"id": "c1", "metric": "excessReturn", "op": "gt", "target": 0}]}
            """);

        // Act
        PlannedWrite thesis = Journals.Item(Journals.Plan(await journal.ReadAsync()), "thesis:KO-2026-12-21-a2");

        // Assert
        JsonNode claim = thesis.Body!["claims"]![0]!;
        ((string)claim["metric"]!).ShouldBe("text");
        ((string)claim["text"]!).ShouldBe("KO price return (no dividends) from 61 minus SPY price return (no dividends) from 600 (both from 2026-12-21) to the last close on or before 2027-12-20 > 0");
    }

    [Fact]
    public async Task GivenAnExcessReturnOrFundamentalsClaim_WhenMapped_ThenTheJuryTextKeepsItsStructuredCondition()
    {
        // Arrange
        ValueJournal journal = await Journals.FixtureAsync();

        // Act
        PlannedWrite thesis = Journals.Item(Journals.Plan(journal), "thesis:KO-2026-12-18-a1");

        // Assert
        JsonArray claims = thesis.Body!["claims"]!.AsArray();
        ((string)claims[1]!["metric"]!).ShouldBe("text");
        claims[1]!["op"].ShouldBeNull();
        ((string)claims[1]!["text"]!).ShouldBe("KO price return (no dividends) from 61.2 minus SPY price return (no dividends) from 590.1 (both from 2026-12-18) to the last close on or before 2027-12-18 > 0", "with the journal's wording it would not fit, so the condition alone is published");
        thesis.Warnings.ShouldContain(w => w.Path == "claims[1].text" && w.Message.StartsWith("Not imported: the claim's wording", StringComparison.Ordinal));
        ((string)claims[2]!["metric"]!).ShouldBe("text");
        ((string)claims[2]!["text"]!).ShouldBe("NROE is above RR (10%) in the latest fiscal year ending by 2027-03-31 (decided on: nroe > 0.1 in the latest fiscal year ending after 2026-12-18 and on or before 2027-03-31)");
        thesis.Warnings.ShouldContain(w => w.Path == "claims[1].metric" && w.Message.Contains("baselines", StringComparison.Ordinal));
        thesis.Warnings.ShouldContain(w => w.Path == "claims[2].metric" && w.Message.Contains("nroe", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenAnOwnerLocaleWithOtherNumberSymbols_WhenMapped_ThenPublishedWordingIsCultureInvariant()
    {
        // Arrange: a culture whose decimal separator and minus sign differ from the wire's.
        ValueJournal journal = await Journals.FixtureAsync();
        CultureInfo local = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        local.NumberFormat.NumberDecimalSeparator = ",";
        local.NumberFormat.NegativeSign = "~";
        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = local;
        try
        {
            // Act
            ImportPlan plan = Journals.Plan(journal);

            // Assert
            string bodies = string.Join("\n", plan.Items.Where(i => i.Body is not null).Select(i => i.Body!.ToJsonString()));
            bodies.ShouldContain("72.4");
            bodies.ShouldContain("61.2");
            bodies.ShouldNotContain("72,4");
            bodies.ShouldNotContain("61,2");
            Journals.Item(plan, "thesis:KO-2026-12-18-a1").Body!["evidence"]!.ToJsonString().ShouldContain("unusualItems = -2;");
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public async Task GivenNoProbabilityModelHoldingsOrMarket_WhenMapped_ThenTheThesisIsInvalidNamingWhatToPass()
    {
        // Arrange
        ValueJournal journal = await Journals.FixtureAsync();
        ImportOptions options = Journals.Options(model: null, probability: null, killProbability: null) with { Holdings = null, Markets = new Dictionary<string, string>() };

        // Act
        PlannedWrite thesis = Journals.Item(Journals.Plan(journal, options), "thesis:KO-2026-12-18-a1");

        // Assert
        thesis.Status.ShouldBe(PlanStatus.Invalid);
        string errors = string.Join("\n", thesis.Errors.Select(e => e.Message));
        errors.ShouldContain("--model");
        errors.ShouldContain("--holdings");
        errors.ShouldContain("--market");
        Journals.Item(Journals.Plan(journal, Journals.Options(probability: null)), "thesis:KO-2026-12-18-a1").Errors
            .ShouldContain(e => e.Message.Contains("--default-probability-bps", StringComparison.Ordinal), "which claims are open, and so which probabilities are needed, follows from the market's calendar");
        Journals.Item(Journals.Plan(journal, Journals.Options(killProbability: null)), "thesis:KO-2026-12-18-a1").Errors
            .ShouldContain(e => e.Message.Contains("--default-kill-probability-bps", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenAMarketQuorixDoesNotRun_WhenMapped_ThenTheThesisIsInvalidNamingTheMarketsItRuns()
    {
        // Arrange
        ValueJournal journal = await Journals.FixtureAsync();

        // Act
        PlannedWrite thesis = Journals.Item(Journals.Plan(journal, Journals.Options() with { Markets = new Dictionary<string, string> { ["KO"] = "lse" } }), "thesis:KO-2026-12-18-a1");

        // Assert
        thesis.Status.ShouldBe(PlanStatus.Invalid);
        thesis.Errors.ShouldContain(e => e.Path == "ticker" && e.Message.Contains("LSE", StringComparison.Ordinal) && e.Message.Contains("NYSE", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""[{"id": "c1", "metric": "price", "op": "ge", "target": 70}, {"id": "c1", "metric": "price", "op": "le", "target": 90}]""", "claims[1].id")]
    [InlineData("""[{"id": "killCriteria[0]", "metric": "text", "text": "A claim named like a generated one"}]""", "killCriteria")]
    public async Task GivenTwoClaimsWithOneKey_WhenMapped_ThenTheRecordIsRefusedBecauseTheirIdsWouldCollide(string claims, string path)
    {
        // Arrange
        using TemporaryJournal journal = new TemporaryJournal().Write("predictions/KO-2026-12-21-u1.json", $$"""
            {"id": "KO-2026-12-21-u1", "ticker": "KO", "madeAt": "2026-12-21", "action": "BUY", "reviewBy": "2027-06-01",
             "claims": {{claims}}, "killCriteria": ["Dividend cut"]}
            """);

        // Act
        PlannedWrite thesis = Journals.Item(Journals.Plan(await journal.ReadAsync()), "thesis:KO-2026-12-21-u1");

        // Assert
        thesis.Status.ShouldBe(PlanStatus.Invalid);
        thesis.Errors.ShouldContain(e => e.Path == path && e.Message.StartsWith("Two claims of this record", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenAnIdTooLongForTheOriginParagraph_WhenMapped_ThenTheThesisIsInvalidNotACrash()
    {
        // Arrange
        string id = "KO-" + new string('x', 2_000) + "-2026-12-21-a1";
        using TemporaryJournal journal = new TemporaryJournal().Write("predictions/long.json", $$"""
            {"id": "{{id}}", "ticker": "KO", "madeAt": "2026-12-21", "action": "BUY", "reviewBy": "2027-06-01", "rationale": "Short.",
             "claims": [{"id": "c1", "metric": "price", "op": "ge", "target": 70}]}
            """);

        // Act
        PlannedWrite thesis = Journals.Item(Journals.Plan(await journal.ReadAsync()), "thesis:" + id);

        // Assert
        thesis.Status.ShouldBe(PlanStatus.Invalid);
        thesis.Errors.ShouldContain(e => e.Path == "id" && e.Message.Contains("body limit", StringComparison.Ordinal));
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
    public async Task GivenMoreThanEightClaims_WhenMapped_ThenTheRecordIsRefusedRatherThanTruncated()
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
        thesis.Status.ShouldBe(PlanStatus.Invalid);
        thesis.Errors.ShouldContain(e => e.Path == "claims" && e.Message.Contains("10 open ones", StringComparison.Ordinal));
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
