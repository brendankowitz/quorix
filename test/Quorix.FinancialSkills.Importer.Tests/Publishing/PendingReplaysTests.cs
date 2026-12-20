// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.FinancialSkills.Importer.Mapping;
using Quorix.FinancialSkills.Importer.Publishing;
using Quorix.FinancialSkills.Importer.Tests.Infrastructure;

namespace Quorix.FinancialSkills.Importer.Tests.Publishing;

/// <summary>Where saved pending writes go in the plan.</summary>
public sealed class PendingReplaysTests
{
    [Fact]
    public void GivenAPendingThesisWhoseRecordIsGone_WhenMerged_ThenItWaitsBehindTheReadyRetrospectives()
    {
        // Arrange: a ready retrospective may be what clears an overdue-retrospective gate for any new thesis.
        ImportPlan plan = new(
        [
            Item("strategy:value", WriteKind.Strategy),
            Item("retro:2027-01-20-KO:KO-2026-12-21-p1", WriteKind.Retrospective),
            Item("thesis:MSFT-2026-12-19-r1", WriteKind.Thesis),
            Item("learning:L1", WriteKind.Learning),
        ], []);
        Dictionary<string, StateEntry> state = new()
        {
            ["thesis:GONE-2026-12-20-a1"] = new StateEntry(StateEntry.Pending, WriteRoutes.Theses, "fsi-1", "{}", [], null, null, null, null, Journals.Now),
            ["learning:L0"] = new StateEntry(StateEntry.Pending, WriteRoutes.Learnings, "fsi-2", "{}", [], null, null, null, null, Journals.Now),
        };

        // Act
        ImportPlan merged = PendingReplays.Merge(plan, state);

        // Assert
        merged.Items.Select(i => i.Key).ShouldBe(
        [
            "strategy:value",
            "retro:2027-01-20-KO:KO-2026-12-21-p1",
            "thesis:MSFT-2026-12-19-r1",
            "thesis:GONE-2026-12-20-a1",
            "learning:L1",
            "learning:L0",
        ]);
        merged.Items.Single(i => i.Key == "thesis:GONE-2026-12-20-a1").Reason.ShouldBe(PendingReplays.Reason);
    }

    private static PlannedWrite Item(string key, WriteKind kind) =>
        new(key, kind, string.Empty, string.Empty, null, [], [], PlanStatus.Ready, null, [], []);
}
