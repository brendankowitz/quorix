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
        ValueJournal journal = await Journals.FixtureAsync();

        // Act
        PlannedWrite retro = Journals.Item(Journals.Plan(journal), "retro:2026-07-01-KO:KO-2026-01-05-a1");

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
        retro.Status.ShouldBe(PlanStatus.Ready);
        retro.Path.ShouldBe("/v1/retrospectives");
        JsonObject body = retro.Body!;
        ((string)body["thesis"]!["id"]!).ShouldBe(ThesisNode);
        ((int)body["thesis"]!["version"]!).ShouldBe(1);
        ((string)body["decision_quality"]!).ShouldBe("good");
        ((string)body["outcome_quality"]!).ShouldBe("mixed");
        body["tested_claims"]!.AsArray().Select(c => (string)c!).ShouldBe(["cl_01J9Z3K4M5N6A", "cl_01J9Z3K4M5N6B"]);
        body["bias_checks"]!.AsArray().Select(c => (string)c!).ShouldBe(["hindsight", "sample_size"], "unanswered and placeholder lines are not checks");
        body["attribution"]!.AsArray().Select(a => $"{(string)a!["factor"]!}={(int)a["share_bps"]!}")
            .ShouldBe(["value_gap_closed=4000", "fundamentals_changed=2000", "market_or_sector_move=3000", "news_or_one_off=1000"]);
        body.ContainsKey("verdict").ShouldBeFalse();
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
        text.ShouldContain("[evidence 1]");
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

        plan.Items.Select(i => i.Kind).ShouldBeInOrder();
    }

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
