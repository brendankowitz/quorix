// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json.Nodes;
using Quorix.Domain.Nodes;
using Quorix.FinancialSkills.Importer.Journal;
using Quorix.FinancialSkills.Importer.Mapping;
using Quorix.FinancialSkills.Importer.Tests.Infrastructure;

namespace Quorix.FinancialSkills.Importer.Tests.Mapping;

/// <summary>Retrospectives and learnings: the adapter table's retro and learnings rows, and the order they need.</summary>
public sealed class RetroAndLearningMappingTests
{
    private const string ThesisNode = "th_01J9Z3K4M5N6P";

    private static readonly Dictionary<string, LearningMapping> L1 = new()
    {
        ["L1"] = new LearningMapping(StrategyParameter.RequiredReturn, "0.01", LearningDirection.Conservative, new Dictionary<string, IReadOnlyList<string>> { ["sector"] = ["consumer_staples"] }),
    };

    [Fact]
    public async Task GivenARetroOnAThesisPublishedInThisRun_WhenMapped_ThenItIsDeferredUntilQuorixOwesOne()
    {
        // Arrange
        using TemporaryJournal journal = OpenPrediction(new TemporaryJournal()).Write("retros/2027-01-20-KO.md", Retro("| c1 | price ge 75 | REJECTED | best close 72 |", string.Empty));

        // Act
        PlannedWrite retro = Journals.Item(Journals.Plan(await journal.ReadAsync()), "retro:2027-01-20-KO:KO-2026-12-21-p1");

        // Assert
        retro.Status.ShouldBe(PlanStatus.Deferred);
        retro.Reason!.ShouldContain("once it expires");
    }

    [Fact]
    public async Task GivenARetroWrittenBeforeItsThesisWasPublished_WhenMapped_ThenItIsInvalidBecauseItReviewsAnUnscoredPeriod()
    {
        // Arrange
        ValueJournal journal = await Journals.FixtureAsync();

        // Act
        PlannedWrite retro = Journals.Item(Journals.Plan(journal, published: Published(new DateOnly(2026, 12, 21))), "retro:2026-07-01-KO:KO-2026-01-05-a1");

        // Assert
        retro.Status.ShouldBe(PlanStatus.Invalid);
        retro.Reason!.ShouldContain("Written before KO-2026-01-05-a1 was published");
    }

    [Fact]
    public async Task GivenARetroAfterItsThesisWasPublished_WhenMapped_ThenItReviewsThatVersionsClaimsWithParsedQualitiesAndChecks()
    {
        // Arrange: the thesis went out before the retro was written.
        ValueJournal journal = await Journals.FixtureAsync();

        // Act
        PlannedWrite retro = Journals.Item(Journals.Plan(journal, published: Published(new DateOnly(2026, 6, 1))), "retro:2026-07-01-KO:KO-2026-01-05-a1");

        // Assert
        retro.Status.ShouldBe(PlanStatus.Ready, string.Join(" | ", retro.Errors.Select(e => $"{e.Path}: {e.Message}")));
        retro.Path.ShouldBe("/v1/retrospectives");
        JsonObject body = retro.Body!;
        ((string)body["thesis"]!["id"]!).ShouldBe(ThesisNode);
        ((int)body["thesis"]!["version"]!).ShouldBe(1);
        ((string)body["decision_quality"]!).ShouldBe("good");
        ((string)body["outcome_quality"]!).ShouldBe("mixed");
        body["tested_claims"]!.AsArray().Select(c => (string)c!).ShouldBe(["cl_01J9Z3K4M5N6A", "cl_01J9Z3K4M5N6B"], "c1 and c3 are reviewed and on the thesis");
        retro.Warnings.ShouldContain(w => w.Path == "Claims" && w.Message.Contains("c2 is not a claim of the Quorix thesis", StringComparison.Ordinal));
        body["bias_checks"]!.AsArray().Select(c => (string)c!).ShouldBe(["hindsight", "sample_size"], "unanswered and placeholder lines are not checks");
        body["attribution"]!.AsArray().Select(a => $"{(string)a!["factor"]!}={(int)a["share_bps"]!}")
            .ShouldBe(["value_gap_closed=4000", "fundamentals_changed=2000", "market_or_sector_move=3000", "news_or_one_off=1000"]);
        body.ContainsKey("verdict").ShouldBeFalse();
        ((string)body["body"]!).ShouldNotContain("<yes / no>", Case.Sensitive, "Quorix refuses angle-bracket markup, and an unfilled template line is no answer");
        retro.Warnings.ShouldContain(w => w.Message.Contains("template placeholder (<yes / no>)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenARetroWithALink_WhenMapped_ThenTheLinkIsUrlEvidenceAndTheBodyIsPlainText()
    {
        // Arrange
        ValueJournal journal = await Journals.FixtureAsync();

        // Act
        JsonObject body = Journals.Item(Journals.Plan(journal, published: Published(new DateOnly(2026, 6, 1))), "retro:2026-07-01-KO:KO-2026-01-05-a1").Body!;

        // Assert
        string text = (string)body["body"]!;
        text.ShouldNotContain("https://");
        text.ShouldContain("Sources: Alpaca bars 2026-07-01, [evidence 1] (illustrative)");
        text.ShouldNotContain("|---");
        text.ShouldNotContain("## ");
        text.ShouldContain("What worked and what did not:");
        ((string)body["evidence"]![0]!["kind"]!).ShouldBe("url");
        ((string)body["evidence"]![0]!["ref"]!).ShouldBe("https://www.sec.gov/example-filing");
    }

    [Fact]
    public async Task GivenAnAdoptedLearningWithAMapping_WhenItsRetroIsPlannedThisRun_ThenItEntersAsAHypothesisDerivedFromThatRetro()
    {
        // Arrange
        ValueJournal journal = await Journals.FixtureAsync();

        // Act
        PlannedWrite learning = Journals.Item(Journals.Plan(journal, Journals.Options(learnings: L1), Published(new DateOnly(2026, 6, 1))), "learning:L1");

        // Assert
        learning.Status.ShouldBe(PlanStatus.Ready);
        learning.Path.ShouldBe("/v1/learnings");
        learning.DependsOn.ShouldBe(["retro:2026-07-01-KO:KO-2026-01-05-a1"]);
        JsonObject body = learning.Body!;
        body["derived_from"]!.AsArray().Select(d => (string)d!).ShouldBe([References.Node("retro:2026-07-01-KO:KO-2026-01-05-a1")]);
        ((string)body["condition"]!).ShouldBe("Raise RR by 1 point for consumer staples after a volume miss");
        ((string)body["adjustment"]!["parameter"]!).ShouldBe("required_return");
        ((string)body["adjustment"]!["delta"]!).ShouldBe("0.01");
        ((string)body["direction"]!).ShouldBe("conservative");
        body.ContainsKey("status").ShouldBeFalse("the server sets a new learning's status");
        learning.Warnings.ShouldContain(w => w.Message.StartsWith("Enters Quorix as a hypothesis", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenALearningWhoseRetrosAreNotOnQuorix_WhenMapped_ThenItIsDeferred()
    {
        // Arrange
        ValueJournal journal = await Journals.FixtureAsync();

        // Act
        PlannedWrite learning = Journals.Item(Journals.Plan(journal, Journals.Options(learnings: L1)), "learning:L1");

        // Assert
        learning.Status.ShouldBe(PlanStatus.Deferred);
    }

    [Fact]
    public async Task GivenARetiredOrUnmappedLearning_WhenMapped_ThenItIsInvalidWithTheReason()
    {
        // Arrange
        ValueJournal journal = await Journals.FixtureAsync();

        // Act
        ImportPlan plan = Journals.Plan(journal, Journals.Options(learnings: L1), Published(new DateOnly(2026, 6, 1)));

        // Assert
        PlannedWrite retired = Journals.Item(plan, "learning:L2");
        retired.Status.ShouldBe(PlanStatus.Invalid);
        retired.Reason!.ShouldContain("retired locally");
        PlannedWrite unmapped = Journals.Item(plan, "learning:L3");
        unmapped.Status.ShouldBe(PlanStatus.Invalid);
        unmapped.Reason!.ShouldContain("add learnings.L3 to the config file");
    }

    [Fact]
    public async Task GivenTheFixtureJournal_WhenMapped_ThenWritesAreOrderedSoEveryReferenceComesFirst()
    {
        // Arrange
        ValueJournal journal = await Journals.FixtureAsync();

        // Act
        ImportPlan plan = Journals.Plan(journal, Journals.Options(learnings: L1), Published(new DateOnly(2026, 6, 1)));

        // Assert
        List<string> keys = [.. plan.Items.Select(i => i.Key)];
        foreach (PlannedWrite item in plan.Items)
        {
            foreach (string dependency in item.DependsOn)
            {
                keys.IndexOf(dependency).ShouldBeLessThan(keys.IndexOf(item.Key), $"{item.Key} needs {dependency}");
            }
        }

        // Retrospectives on earlier theses go before new theses: an overdue one makes Quorix refuse new theses.
        plan.Items.Select(i => i.Kind).ShouldBe([.. plan.Items.Select(i => i.Kind).OrderBy(k => Array.IndexOf(SendOrder, k))]);
        keys.IndexOf("retro:2026-07-01-KO:KO-2026-01-05-a1").ShouldBeLessThan(keys.IndexOf("thesis:KO-2026-12-18-a1"));
    }

    [Fact]
    public async Task GivenARetroNamingNoClaimOfTheThesis_WhenMapped_ThenItIsInvalidRatherThanTestUnrelatedClaims()
    {
        // Arrange
        using TemporaryJournal journal = OpenPrediction(new TemporaryJournal()).Write("retros/2027-01-20-KO.md", Retro("| c9 | price ge 75 | REJECTED | best close 72 |", string.Empty));

        // Act
        PlannedWrite retro = Journals.Item(Journals.Plan(await journal.ReadAsync(), published: PublishedP1()), "retro:2027-01-20-KO:KO-2026-12-21-p1");

        // Assert
        retro.Status.ShouldBe(PlanStatus.Invalid);
        retro.Errors.ShouldContain(e => e.Path == "Claims" && e.Message.Contains("names none of the claims", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenARetroOnTwoPredictions_WhenMapped_ThenOnlyClaimsNamedWithTheirPredictionAreTested()
    {
        // Arrange
        string retro = Retro("| KO-2026-12-21-p1 c1 | price ge 75 | REJECTED | 72 |\n| c1 | ambiguous | REJECTED | 72 |", string.Empty)
            .Replace("Predictions reviewed: KO-2026-12-21-p1 (2026-12-21)", "Predictions reviewed: KO-2026-12-21-p1, KO-2026-12-21-p2", StringComparison.Ordinal);
        using TemporaryJournal journal = OpenPrediction(new TemporaryJournal()).Write("retros/2027-01-20-KO.md", retro);

        // Act
        PlannedWrite item = Journals.Item(Journals.Plan(await journal.ReadAsync(), published: PublishedP1()), "retro:2027-01-20-KO:KO-2026-12-21-p1");

        // Assert
        item.Body!["tested_claims"]!.AsArray().Select(c => (string)c!).ShouldBe(["cl_01J9Z3K4M5N6A"]);
        item.Warnings.ShouldContain(w => w.Message.Contains("does not say which of the reviewed predictions", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false, "news [link not imported]", null)]
    [InlineData(true, "news [evidence 2]", true)]
    public async Task GivenMarkdownLinks_WhenMapped_ThenEachBecomesItsLabelAndEvidenceNumberUnderTheServersLinkPolicy(bool leads, string expected, bool? lead)
    {
        // Arrange
        string links = "- Process: see [the 10-K](https://www.sec.gov/x10k) and [news](https://news.example.com/story); also <https://www.sec.gov/auto>.";
        using TemporaryJournal journal = OpenPrediction(new TemporaryJournal()).Write("retros/2027-01-20-KO.md", Retro("| c1 | price ge 75 | REJECTED | 72 |", links));

        // Act
        PlannedWrite item = Journals.Item(Journals.Plan(await journal.ReadAsync(), Journals.Options(linksAsLeads: leads), PublishedP1()), "retro:2027-01-20-KO:KO-2026-12-21-p1");

        // Assert
        item.Status.ShouldBe(PlanStatus.Ready, string.Join("; ", item.Errors.Select(e => e.Message)));
        string body = (string)item.Body!["body"]!;
        body.ShouldContain("the 10-K [evidence 1]");
        body.ShouldContain(expected);
        body.ShouldNotContain("](");
        JsonArray evidence = item.Body!["evidence"]!.AsArray();
        evidence.Count.ShouldBe(lead is null ? 2 : 3);
        ((bool?)evidence[1]!["lead"]).ShouldBe(lead);
        if (!leads)
        {
            item.Warnings.ShouldContain(w => w.Message.Contains("--links-as-leads", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task GivenMoreLinksThanTheEvidenceCap_WhenMapped_ThenEveryNumberInTheTextNamesAnItemThatIsSent()
    {
        // Arrange
        string links = "- Process: " + string.Join(" ", Enumerable.Range(1, 10).Select(i => $"https://www.sec.gov/f{i}"));
        using TemporaryJournal journal = OpenPrediction(new TemporaryJournal()).Write("retros/2027-01-20-KO.md", Retro("| c1 | price ge 75 | REJECTED | 72 |", links));

        // Act
        PlannedWrite item = Journals.Item(Journals.Plan(await journal.ReadAsync(), published: PublishedP1()), "retro:2027-01-20-KO:KO-2026-12-21-p1");

        // Assert
        item.Body!["evidence"]!.AsArray().Count.ShouldBe(8);
        string body = (string)item.Body!["body"]!;
        body.ShouldContain("[evidence 8]");
        body.ShouldNotContain("[evidence 9]");
        body.Split("[link not imported]").Length.ShouldBe(3, "the ninth and tenth links");
    }

    [Fact]
    public async Task GivenTwoLearningRowsWithOneId_WhenMapped_ThenTheRepeatIsInvalidUnderItsOwnKey()
    {
        // Arrange
        using TemporaryJournal journal = new TemporaryJournal().Write("learnings.md", """
            | Id | Statement | Status | Evidence (retro ids) |
            |---|---|---|---|
            | L1 | Raise RR by 1 point for staples | hypothesis | 2026-07-01-KO |
            | L1 | Lower RR for staples | hypothesis | 2026-07-01-KO |
            """);

        // Act
        ImportPlan plan = Journals.Plan(await journal.ReadAsync(), Journals.Options(learnings: L1));

        // Assert
        plan.Items.Count(i => i.Key == "learning:L1").ShouldBe(1);
        PlannedWrite repeat = plan.Items.Single(i => i.Key.StartsWith("learning:L1@", StringComparison.Ordinal));
        repeat.Status.ShouldBe(PlanStatus.Invalid);
        repeat.Reason!.ShouldContain("has the id L1");
    }

    [Fact]
    public async Task GivenALearningCitingARetroThatIsNotOnQuorix_WhenMapped_ThenTheDroppedCitationIsAWarning()
    {
        // Arrange
        using TemporaryJournal journal = new TemporaryJournal().Write("learnings.md", """
            | Id | Statement | Status | Evidence (retro ids) |
            |---|---|---|---|
            | L1 | Raise RR by 1 point for staples | hypothesis | 2027-01-20-KO, 2027-02-01-PEP |
            """);
        Dictionary<string, PublishedItem> published = new() { ["retro:2027-01-20-KO:KO-2026-12-21-p1"] = new PublishedItem("rt_01J9Z3K4M5N6P", 1, Journals.Now, new Dictionary<string, string>()) };

        // Act
        PlannedWrite learning = Journals.Item(Journals.Plan(await journal.ReadAsync(), Journals.Options(learnings: L1), published), "learning:L1");

        // Assert
        learning.Status.ShouldBe(PlanStatus.Ready);
        learning.Body!["derived_from"]!.AsArray().Select(d => (string)d!).ShouldBe(["rt_01J9Z3K4M5N6P"]);
        learning.Warnings.ShouldContain(w => w.Path == "line 3" && w.Message.Contains("retrospective 2027-02-01-PEP", StringComparison.Ordinal), string.Join(" | ", learning.Warnings.Select(w => $"{w.Path}: {w.Message}")));
    }

    [Fact]
    public async Task GivenACompletedComparisonAndATemplatePlaceholder_WhenMapped_ThenOnlyThePlaceholderLineIsLeftOut()
    {
        // Arrange
        using TemporaryJournal journal = OpenPrediction(new TemporaryJournal()).Write(
            "retros/2027-01-20-KO.md",
            Retro("| c1 | price ge 75 | REJECTED | 72 |", "- Screen: P/E < 15 and ROE > 12% held at the call.\n- Survivorship: <yes / no>"));

        // Act
        PlannedWrite retro = Journals.Item(Journals.Plan(await journal.ReadAsync(), published: PublishedP1()), "retro:2027-01-20-KO:KO-2026-12-21-p1");

        // Assert
        retro.Status.ShouldBe(PlanStatus.Ready, string.Join(" | ", retro.Errors.Select(e => e.Message)));
        string body = (string)retro.Body!["body"]!;
        body.ShouldContain("Screen: P/E < 15 and ROE > 12% held at the call.");
        body.ShouldNotContain("Survivorship");
    }

    [Fact]
    public async Task GivenABareUrlEndingASentence_WhenMapped_ThenTheFullStopStaysInTheProseAndOutOfTheUrl()
    {
        // Arrange
        using TemporaryJournal journal = OpenPrediction(new TemporaryJournal()).Write(
            "retros/2027-01-20-KO.md",
            Retro("| c1 | price ge 75 | REJECTED | 72 |", "- Filing: https://www.sec.gov/x. Also (https://www.sec.gov/y), done."));

        // Act
        PlannedWrite retro = Journals.Item(Journals.Plan(await journal.ReadAsync(), published: PublishedP1()), "retro:2027-01-20-KO:KO-2026-12-21-p1");

        // Assert
        retro.Body!["evidence"]!.AsArray().Select(e => (string)e!["ref"]!).ShouldBe(["https://www.sec.gov/x", "https://www.sec.gov/y"]);
        ((string)retro.Body!["body"]!).ShouldContain("Filing: [evidence 1]. Also ([evidence 2]), done.");
    }

    private static readonly WriteKind[] SendOrder = [WriteKind.Strategy, WriteKind.Retrospective, WriteKind.Thesis, WriteKind.Learning, WriteKind.File];

    private static TemporaryJournal OpenPrediction(TemporaryJournal journal) => journal.Write("predictions/KO-2026-12-21-p1.json", """
        {"id": "KO-2026-12-21-p1", "ticker": "KO", "madeAt": "2026-12-21", "action": "BUY", "reviewBy": "2027-01-15",
         "claims": [{"id": "c1", "metric": "price", "op": "ge", "target": 75}]}
        """);

    private static string Retro(string claimRows, string extra) => $"""
        # Retrospective: KO (2027-01-20)

        Predictions reviewed: KO-2026-12-21-p1 (2026-12-21)

        ## Claims

        | Claim | Metric | Verdict | Evidence |
        |---|---|---|---|
        {claimRows}

        ## Attribution

        - Luck or process? Decision quality (judged on what was known then): good. Outcome quality: poor.

        ## What worked and what did not

        - Process: the target was too near.
        {extra}
        """;

    /// <summary>State in which an earlier run published KO-2026-12-21-p1 (claim c1) on 2026-12-21.</summary>
    private static Dictionary<string, PublishedItem> PublishedP1() => new()
    {
        ["thesis:KO-2026-12-21-p1"] = new PublishedItem(ThesisNode, 1, Journals.Now, new Dictionary<string, string> { ["c1"] = "cl_01J9Z3K4M5N6A" }),
    };

    /// <summary>State in which an earlier run published KO-2026-01-05-a1 (claims c1 and c3) on <paramref name="acceptedOn"/>.</summary>
    private static Dictionary<string, PublishedItem> Published(DateOnly acceptedOn) => new()
    {
        ["thesis:KO-2026-01-05-a1"] = new PublishedItem(
            ThesisNode,
            1,
            new DateTimeOffset(acceptedOn, new TimeOnly(15, 0), TimeSpan.Zero),
            new Dictionary<string, string> { ["c1"] = "cl_01J9Z3K4M5N6A", ["c3"] = "cl_01J9Z3K4M5N6B" }),
    };
}
