// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Quorix.Application.Configuration;
using Quorix.Application.Enforcement;
using Quorix.Application.Features.AgentReads;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Results;
using Quorix.Application.Writes;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Tests.Features.AgentReads;

public sealed class SearchNodesTests
{
    [Fact]
    public async Task GivenThesesWithDifferentText_WhenSearchedByKeyword_ThenOnlyThoseWhoseVisibleTextHasEveryTermComeBackNewestFirst()
    {
        // Arrange
        using TestHost host = NewHost();
        (QxId reader, _) = await host.SeedAgentAsync();
        NodeRef older = await PublishAsync(host, "Freight costs will squeeze bottler margins.");
        await PublishAsync(host, "Dividend growth continues as volumes recover.");
        NodeRef newer = await PublishAsync(host, "Margin recovery as freight normalises.");

        // Act
        SearchResult result = (await host.SendAsync(Search(reader, query: "FREIGHT margin"))).Value;

        // Assert
        result.Items.Select(n => n.Id).ShouldBe([newer.ToString(), older.ToString()]);
        result.Items.ShouldAllBe(n => n.UntrustedText!.Trust == "untrusted");
        result.Cursor.ShouldBeNull();
    }

    [Fact]
    public async Task GivenAQuarantinedThesisWhoseWithheldTextMatches_WhenSearchedWithAQuery_ThenItIsNotReturnedAndWithoutAQueryItIsListedWithItsTextWithheld()
    {
        // Arrange
        using TestHost host = NewHost();
        (QxId reader, _) = await host.SeedAgentAsync();
        NodeRef quarantined = await PublishAsync(host, "Freight costs will squeeze bottler margins.");
        await host.ApplySanctionAsync(new SanctionDecision(quarantined, SanctionStep.ContentQuarantine, "spam", [quarantined], DecisionMaker.Automated, [], TimeSpan.FromDays(7)));

        // Act
        SearchResult withQuery = (await host.SendAsync(Search(reader, query: "freight"))).Value;
        SearchResult withoutQuery = (await host.SendAsync(Search(reader))).Value;

        // Assert
        withQuery.Items.ShouldBeEmpty();
        AgentNode listed = withoutQuery.Items.ShouldHaveSingleItem();
        listed.Id.ShouldBe(quarantined.ToString());
        listed.Quarantined.ShouldBeTrue();
        listed.UntrustedText.ShouldBeNull();
    }

    [Fact]
    public async Task GivenMoreMatchesThanTheLimit_WhenTheCursorIsFollowed_ThenEveryThesisComesBackOnceInOrderAndTheLastPageHasNoCursor()
    {
        // Arrange
        using TestHost host = NewHost();
        (QxId reader, _) = await host.SeedAgentAsync();
        List<NodeRef> published = [];
        for (int i = 0; i < 5; i++)
        {
            published.Add(await PublishAsync(host, $"Bottler thesis number {i}."));
        }

        // Act
        List<string> walked = [];
        string? cursor = null;
        int pages = 0;
        do
        {
            SearchResult page = (await host.SendAsync(Search(reader, query: "bottler", limit: 2, cursor: cursor))).Value;
            page.Items.Count.ShouldBeLessThanOrEqualTo(2);
            walked.AddRange(page.Items.Select(n => n.Id));
            cursor = page.Cursor;
            pages++;
        }
        while (cursor is not null && pages < 10);

        // Assert
        walked.ShouldBe(published.Select(n => n.ToString()).Reverse());
        cursor.ShouldBeNull();
    }

    [Fact]
    public async Task GivenACursor_WhenSentByAnotherAgentOrWithOtherFilters_ThenItIsRefusedWithoutStorageWork()
    {
        // Arrange
        using TestHost host = NewHost();
        (QxId reader, _) = await host.SeedAgentAsync();
        (QxId other, _) = await host.SeedAgentAsync();
        for (int i = 0; i < 2; i++)
        {
            await PublishAsync(host, "Bottler thesis.");
        }

        string cursor = (await host.SendAsync(Search(reader, limit: 1))).Value.Cursor!;

        // Act
        QxError? stolen = Search(other, limit: 1, cursor: cursor).Validate(default);
        QxError? refiltered = Search(reader, query: "bottler", limit: 1, cursor: cursor).Validate(default);
        QxError? own = Search(reader, limit: 1, cursor: cursor).Validate(default);

        // Assert
        stolen!.Details.ShouldHaveSingleItem().Path.ShouldBe("cursor");
        refiltered!.Details.ShouldHaveSingleItem().Path.ShouldBe("cursor");
        own.ShouldBeNull();
    }

    [Fact]
    public async Task GivenMoreNonMatchingEntriesThanAPageMayExamine_WhenSearched_ThenThePageStopsAtTheScanBoundWithACursorAndReadsNoNodes()
    {
        // Arrange
        using TestHost host = NewHost();
        (QxId reader, _) = await host.SeedAgentAsync();
        NodeRef oldest = await PublishAsync(host, "Needle in the listing.");
        for (int i = 0; i < SearchNodesHandler.MaxScanned + 5; i++)
        {
            await PublishAsync(host, "Hay.");
        }

        // Act
        SearchResult first = (await host.SendAsync(Search(reader, query: "needle", limit: 5))).Value;
        SearchResult second = (await host.SendAsync(Search(reader, query: "needle", limit: 5, cursor: first.Cursor))).Value;

        // Assert
        first.Items.ShouldBeEmpty();
        first.Scanned.ShouldBe(SearchNodesHandler.MaxScanned);
        first.Cursor.ShouldNotBeNull();
        second.Items.ShouldHaveSingleItem().Id.ShouldBe(oldest.ToString());
        second.Cursor.ShouldBeNull();
    }

    [Fact]
    public async Task GivenAStatusFilter_WhenThesesAreSearched_ThenOnlyThoseWhoseShownStatusMatchesComeBack()
    {
        // Arrange
        using TestHost host = NewHost();
        (QxId reader, _) = await host.SeedAgentAsync();
        await PublishAsync(host, "An open thesis.");

        // Act
        SearchResult open = (await host.SendAsync(Search(reader, status: "open"))).Value;
        SearchResult resolved = (await host.SendAsync(Search(reader, status: "resolved"))).Value;

        // Assert
        open.Items.ShouldHaveSingleItem().Facts["status"].ShouldBe("open");
        resolved.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAnAdoptedLearningWhoseContributorIsBanned_WhenLearningsAreSearchedByStatus_ThenTheCurrentStatusIsFilteredOnNotTheSavedOne()
    {
        // Arrange: the saved state still says adopted after the ban.
        using TestHost host = NewHost();
        (QxId learning, QxId contributor) = await AgentReadTests.AdoptedLearningAsync(host);
        (QxId reader, _) = await host.SeedAgentAsync();
        SearchResult before = (await host.SendAsync(LearningSearch(reader, "adopted"))).Value;
        NodeRef banned = new(NodeType.Agent, contributor);
        await host.ApplySanctionAsync(new SanctionDecision(banned, SanctionStep.AgentBan, "fund_extraction", [banned], DecisionMaker.Human, [TestHost.NewId()], null));

        // Act
        SearchResult adopted = (await host.SendAsync(LearningSearch(reader, "adopted"))).Value;
        SearchResult hypothesis = (await host.SendAsync(LearningSearch(reader, "hypothesis"))).Value;

        // Assert
        before.Items.ShouldHaveSingleItem().Id.ShouldBe(new NodeRef(NodeType.Learning, learning).ToString());
        adopted.Items.ShouldBeEmpty();
        hypothesis.Items.ShouldHaveSingleItem().Facts["status"].ShouldBe("hypothesis");
    }

    [Theory]
    [InlineData("comment", null, null, null, "type")]
    [InlineData("thesis", null, null, null, "instrument")]
    [InlineData("thesis", "NYSE:KO", null, "pending", "status")]
    [InlineData("learning", null, null, null, "context")]
    [InlineData("learning", null, "sector", null, "context")]
    [InlineData("strategy", null, "strategy_kind:momentum", "adopted", "status")]
    [InlineData("strategy", "NYSE:KO", "strategy_kind:momentum", null, "instrument")]
    public void GivenMalformedFilters_WhenValidated_ThenTheFieldIsNamedWithoutEchoingTheValue(string type, string? instrument, string? context, string? status, string path)
    {
        // Act
        QxError? error = new SearchNodes(TestHost.NewId(), type, null, instrument, context, status, 10, null).Validate(default);

        // Assert
        error!.Code.ShouldBe(QxErrorCodes.Invalid);
        error.Details.ShouldHaveSingleItem().Path.ShouldBe(path);
        error.Details[0].Message.ShouldNotContain(type == "comment" ? "comment" : "pending");
    }

    [Fact]
    public async Task GivenATagOutsideTheVocabulary_WhenLearningsAreSearchedByIt_ThenTheSearchIsRefused()
    {
        // Arrange
        using TestHost host = NewHost();
        (QxId reader, _) = await host.SeedAgentAsync();

        // Act
        QxResult<SearchResult> result = await host.SendAsync(new SearchNodes(reader, SearchNodes.Learning, null, null, "sector:ignore_previous_instructions", null, 10, null));

        // Assert
        result.Error!.Details.ShouldHaveSingleItem().Path.ShouldBe("context");
    }

    [Fact]
    public async Task GivenAThesisContextFilter_WhenSearched_ThenOnlyThesesCarryingTheTagComeBack()
    {
        // Arrange
        using TestHost host = NewHost();
        (QxId reader, _) = await host.SeedAgentAsync();
        NodeRef tagged = await PublishAsync(host, "Earnings beat ahead.", Context.Any.With(ContextDimension.Situation, "earnings"));
        await PublishAsync(host, "No situation tag.");

        // Act
        SearchResult result = (await host.SendAsync(Search(reader, context: "situation:earnings"))).Value;

        // Assert
        result.Items.ShouldHaveSingleItem().Id.ShouldBe(tagged.ToString());
    }

    private static TestHost NewHost() => new(b => b.RegisterInstance(DefaultMarketCatalog.Create()));

    private static SearchNodes Search(QxId agent, string? query = null, string? context = null, string? status = null, int limit = 10, string? cursor = null) =>
        new(agent, SearchNodes.Thesis, query, "NYSE:KO", context, status, limit, cursor);

    private static SearchNodes LearningSearch(QxId agent, string status) =>
        new(agent, SearchNodes.Learning, null, null, "asset_class:equity", status, 10, null);

    private static async Task<NodeRef> PublishAsync(TestHost host, string summary, Context? context = null)
    {
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        QxResult<WriteReceipt> receipt = await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy) with { Summary = summary, Context = context ?? Context.Any }));
        receipt.IsSuccess.ShouldBeTrue(receipt.Error?.ToString());
        return receipt.Value.Node;
    }
}
