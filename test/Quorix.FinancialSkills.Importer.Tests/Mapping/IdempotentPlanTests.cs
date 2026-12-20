// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.FinancialSkills.Importer.Journal;
using Quorix.FinancialSkills.Importer.Mapping;
using Quorix.FinancialSkills.Importer.Publishing;
using Quorix.FinancialSkills.Importer.Tests.Infrastructure;

namespace Quorix.FinancialSkills.Importer.Tests.Mapping;

/// <summary>Re-running the planner: the same inputs give the same plan and keys; published items are skipped.</summary>
public sealed class IdempotentPlanTests
{
    [Fact]
    public async Task GivenTheSameJournalOptionsAndState_WhenPlannedTwice_ThenEveryBodyAndIdempotencyKeyIsIdentical()
    {
        // Arrange
        ValueJournal first = await Journals.FixtureAsync();
        ValueJournal second = await Journals.FixtureAsync();

        // Act
        ImportPlan a = Journals.Plan(first);
        ImportPlan b = Journals.Plan(second);

        // Assert
        a.Items.Select(i => i.Key).ShouldBe(b.Items.Select(i => i.Key));
        foreach ((PlannedWrite x, PlannedWrite y) in a.Items.Zip(b.Items))
        {
            x.Body?.ToJsonString().ShouldBe(y.Body?.ToJsonString());
            if (x.Body is not null)
            {
                Publisher.IdempotencyKey(x.Key, x.Body.ToJsonString()).ShouldBe(Publisher.IdempotencyKey(y.Key, y.Body!.ToJsonString()));
            }
        }
    }

    [Fact]
    public void GivenTwoItemsOrTwoBodies_WhenKeyed_ThenTheKeysDifferAndFitTheHeader()
    {
        // Act
        string key = Publisher.IdempotencyKey("thesis:KO-2026-12-18-a1", "{\"a\":1}");

        // Assert
        key.ShouldNotBe(Publisher.IdempotencyKey("thesis:KO-2026-12-18-a2", "{\"a\":1}"));
        key.ShouldNotBe(Publisher.IdempotencyKey("thesis:KO-2026-12-18-a1", "{\"a\":2}"));
        key.Length.ShouldBeLessThanOrEqualTo(128);
        key.ShouldAllBe(c => c >= '!' && c <= '~');
    }

    [Fact]
    public async Task GivenItemsAnEarlierRunPublished_WhenPlanned_ThenTheyAreSkippedAndTheirIdsFeedReferences()
    {
        // Arrange
        ValueJournal journal = await Journals.FixtureAsync();
        Dictionary<string, PublishedItem> published = new()
        {
            ["strategy:value"] = new PublishedItem("st_01J9Z3K4M5N6P", 1, Journals.Now, new Dictionary<string, string>()),
            ["thesis:KO-2026-12-18-a1"] = new PublishedItem("th_01J9Z3K4M5N6Q", 1, Journals.Now, new Dictionary<string, string> { ["c1"] = "cl_01J9Z3K4M5N6R" }),
        };

        // Act
        ImportPlan plan = Journals.Plan(journal, published: published);

        // Assert
        PlannedWrite done = Journals.Item(plan, "thesis:KO-2026-12-18-a1");
        done.Status.ShouldBe(PlanStatus.Published);
        done.Body.ShouldBeNull();
        Journals.Item(plan, "strategy:value").Status.ShouldBe(PlanStatus.Published, "a published strategy is declared, not published again");
        PlannedWrite other = Journals.Item(plan, "thesis:MSFT-2026-12-19-r1");
        ((string)other.Body!["strategy"]!["id"]!).ShouldBe("st_01J9Z3K4M5N6P");
        other.DependsOn.ShouldBeEmpty();
    }

    [Fact]
    public void GivenABodyWithReferences_WhenResolved_ThenOnlyWholeReferenceStringsAreReplaced()
    {
        // Arrange
        System.Text.Json.Nodes.JsonObject body = System.Text.Json.Nodes.JsonNode.Parse($$"""
            {"strategy": {"id": "{{References.Node("strategy:value")}}", "version": 1}, "summary": "see {{References.Node("strategy:value")}}", "derived_from": ["{{References.Node("retro:a:b")}}"], "claims": [{"kind": "price"}, "plain"]}
            """)!.AsObject();

        // Act
        System.Text.Json.Nodes.JsonObject resolved = References.Resolve(body, key => key == "strategy:value" ? "st_X" : "rt_Y");

        // Assert
        ((string)resolved["strategy"]!["id"]!).ShouldBe("st_X");
        ((string)resolved["summary"]!).ShouldContain("{{node:strategy:value}}", customMessage: "a reference inside other text is journal text, not a reference");
        ((string)resolved["derived_from"]![0]!).ShouldBe("rt_Y");
        resolved["claims"]!.ToJsonString().ShouldBe("""[{"kind":"price"},"plain"]""", "values that are not references stay in place, arrays included");
        ((string)body["strategy"]!["id"]!).ShouldBe(References.Node("strategy:value"), "the planned body is not changed");
    }
}
