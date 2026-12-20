// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Stores;
using Quorix.DataLayer.Testing;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Tests;

/// <summary>
/// The <c>Feedback</c> rows as <c>.github/workflows/feedback-sync.yml</c> reads them with the Azure CLI: a
/// <c>pending</c> row per unsynced report naming its row, and the report row's columns. A change here
/// needs the same change in the workflow.
/// </summary>
public sealed class AzureFeedbackLayoutTests(AzuriteFixture fixture)
{
    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAnAcceptedAgentReport_WhenItsRowsAreReadRaw_ThenThePendingRowNamesTheReportRowWithTheColumnsTheSyncReads()
    {
        // Arrange
        AzureFeedbackStore store = new(fixture.Tables);
        FeedbackSubmitter agent = FeedbackSubmitter.Agent(Samples.NewId(), Samples.NewHandle(), Samples.Unique(32));
        FeedbackReport report = new(
            Samples.NewId(), FeedbackKind.Bug, "qx_digest repeats an item", "The same item came twice.",
            new FeedbackContext("qx_digest", "4bf92f3577b34da6a3ce929d0e0e4736", "server_error", 500, Samples.Now, ["Call qx_digest twice."]),
            agent, Samples.Now);

        // Act
        await store.SubmitAsync(report, 10, Day, Ct);
        TableEntity pending = (await fixture.Tables.Feedback.GetEntityAsync<TableEntity>("pending", report.Id.ToString(), cancellationToken: Ct)).Value;
        TableEntity row = (await fixture.Tables.Feedback.GetEntityAsync<TableEntity>(pending.GetString("rp"), pending.GetString("rr"), cancellationToken: Ct)).Value;

        // Assert
        pending.GetString("rp").ShouldBe("ag:" + agent.AgentId);
        pending.GetString("rr").ShouldBe("r:" + report.Id);
        row.GetString("rf").ShouldBe("fb_" + report.Id);
        row.GetInt32("k").ShouldBe(1);
        row.GetInt32("st").ShouldBe(1);
        row.GetString("su").ShouldBe(report.Summary);
        row.GetString("de").ShouldBe(report.Details);
        row.GetString("to").ShouldBe("qx_digest");
        row.GetString("rq").ShouldBe("4bf92f3577b34da6a3ce929d0e0e4736");
        row.GetString("ec").ShouldBe("server_error");
        row.GetInt32("hs").ShouldBe(500);
        row.GetString("sp").ShouldBe("""["Call qx_digest twice."]""");
        row.GetString("hd").ShouldBe(agent.Handle!.Value.Value);
        row.GetInt64("ra").ShouldBe(Samples.Now.UtcTicks);
        row.GetString("nh").ShouldBe(agent.NetworkHash);
        row.ContainsKey("nr").ShouldBeFalse();
    }

    [Fact]
    public async Task GivenARefusedReport_WhenTheTableIsRead_ThenNoPendingRowIsLeftForIt()
    {
        // Arrange
        AzureFeedbackStore store = new(fixture.Tables);
        FeedbackSubmitter network = FeedbackSubmitter.Anonymous(Samples.Unique(32));
        FeedbackReport first = new(Samples.NewId(), FeedbackKind.Bug, "Token endpoint refuses", "Details.", FeedbackContext.None, network, Samples.Now);
        FeedbackReport repeat = first with { Id = Samples.NewId() };
        FeedbackReport overLimit = first with { Id = Samples.NewId(), Summary = "Another report" };
        await store.SubmitAsync(first, 1, Day, Ct);

        // Act
        FeedbackSubmission duplicate = await store.SubmitAsync(repeat, 1, Day, Ct);
        FeedbackSubmission limited = await store.SubmitAsync(overLimit, 1, Day, Ct);

        // Assert
        duplicate.ShouldBeOfType<FeedbackSubmission.Duplicate>();
        limited.ShouldBeOfType<FeedbackSubmission.LimitReached>();
        (await fixture.Tables.Feedback.GetEntityIfExistsAsync<TableEntity>("pending", first.Id.ToString(), cancellationToken: Ct)).HasValue.ShouldBeTrue();
        (await fixture.Tables.Feedback.GetEntityIfExistsAsync<TableEntity>("pending", repeat.Id.ToString(), cancellationToken: Ct)).HasValue.ShouldBeFalse();
        (await fixture.Tables.Feedback.GetEntityIfExistsAsync<TableEntity>("pending", overLimit.Id.ToString(), cancellationToken: Ct)).HasValue.ShouldBeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenAReportTheSyncPublished_WhenItIsSentAgain_ThenTheDuplicateAnswerCarriesTheIssueWhateverTheColumnTypes(bool typed)
    {
        // Arrange: the merge the workflow makes, with the CLI's type annotation applied or not.
        AzureFeedbackStore store = new(fixture.Tables);
        FeedbackSubmitter agent = FeedbackSubmitter.Agent(Samples.NewId(), Samples.NewHandle(), Samples.Unique(32));
        FeedbackReport report = new(Samples.NewId(), FeedbackKind.Feature, "Add a markets filter", "Filter by market.", FeedbackContext.None, agent, Samples.Now);
        await store.SubmitAsync(report, 10, Day, Ct);
        TableEntity synced = new("ag:" + agent.AgentId, "r:" + report.Id)
        {
            ["st"] = typed ? 2 : "2",
            ["nr"] = typed ? 42 : "42",
            ["iu"] = "https://github.com/brendankowitz/quorix/issues/42",
        };
        await fixture.Tables.Feedback.UpdateEntityAsync(synced, Azure.ETag.All, TableUpdateMode.Merge, Ct);
        await fixture.Tables.Feedback.DeleteEntityAsync("pending", report.Id.ToString(), cancellationToken: Ct);

        // Act
        FeedbackSubmission again = await store.SubmitAsync(report with { Id = Samples.NewId() }, 10, Day, Ct);

        // Assert
        FeedbackReport existing = again.ShouldBeOfType<FeedbackSubmission.Duplicate>().Existing;
        existing.Id.ShouldBe(report.Id);
        existing.Status.ShouldBe(FeedbackStatus.Synced);
        existing.IssueNumber.ShouldBe(42);
        existing.IssueUrl.ShouldBe(new Uri("https://github.com/brendankowitz/quorix/issues/42"));
    }
}
