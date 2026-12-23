// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Text;
using System.Globalization;
using System.Text;
using Autofac;
using Quorix.Application.Configuration;
using Quorix.Application.Enforcement;
using Quorix.Application.Features.AgentReads;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Reads;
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
    public async Task GivenACursor_WhenSentByAnotherAgentWithOtherFiltersOrAltered_ThenItIsAnsweredAsExpiredAndAMalformedOneAsTheCursorField()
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
        char[] altered = cursor.ToCharArray();
        altered[cursor.Length / 2] = altered[cursor.Length / 2] == 'A' ? 'B' : 'A';
        byte[] bytes = Base64Url.DecodeFromChars(cursor);
        bytes[0] = (byte)(CursorProtector.FormatVersion + 1);
        string otherVersion = Base64Url.EncodeToString(bytes);
        string[] malformed = ["!!not-base64", new string('A', SearchCursor.MaxLength + 1), otherVersion, "AQID"];

        // Act
        QxResult<SearchResult> stolen = await host.SendAsync(Search(other, limit: 1, cursor: cursor));
        QxResult<SearchResult> refiltered = await host.SendAsync(Search(reader, query: "bottler", limit: 1, cursor: cursor));
        QxResult<SearchResult> tampered = await host.SendAsync(Search(reader, limit: 1, cursor: new string(altered)));
        List<QxResult<SearchResult>> malformedResults = [];
        foreach (string value in malformed)
        {
            malformedResults.Add(await host.SendAsync(Search(reader, limit: 1, cursor: value)));
        }

        QxResult<SearchResult> own = await host.SendAsync(Search(reader, limit: 1, cursor: cursor));

        // Assert: one that has the form but does not open is expired, as after a key rotation.
        foreach (QxResult<SearchResult> refused in new[] { stolen, refiltered, tampered })
        {
            refused.Error.ShouldBe(SearchNodes.ExpiredCursor);
            refused.Error!.Code.ShouldBe(QxErrorCodes.CursorExpired);
        }

        foreach (QxResult<SearchResult> refused in malformedResults)
        {
            refused.Error!.Code.ShouldBe(QxErrorCodes.Invalid);
            refused.Error.Details.ShouldHaveSingleItem().Path.ShouldBe("cursor");
        }

        own.IsSuccess.ShouldBeTrue();
        own.Value.Items.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task GivenAPageThatEndsOnHiddenTheses_WhenItsCursorIsDecoded_ThenNoHiddenIdOrStoragePositionAppearsAndTheNextPageFindsTheVisibleOne()
    {
        // Arrange: one visible thesis, then a page's worth of theses by an author who is then banned.
        using TestHost host = NewHost();
        (QxId reader, _) = await host.SeedAgentAsync();
        NodeRef visible = await PublishAsync(host, "Visible thesis.");
        (QxId banned, QxId bannedOwner) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(banned, bannedOwner);
        List<string> hidden = [];
        for (int i = 0; i < SearchNodesHandler.MaxScanned; i++)
        {
            if (i % 10 == 9)
            {
                host.Time.Advance(TimeSpan.FromDays(1)); // the daily thesis quota
            }

            QxResult<WriteReceipt> receipt = await host.SendAsync(new PublishThesis(banned, TestHost.Ko, host.Thesis(strategy) with { Summary = $"Hidden thesis {i}." }));
            receipt.IsSuccess.ShouldBeTrue($"{i}: {receipt.Error}");
            hidden.Add(receipt.Value.Node.Id.ToString());
        }

        NodeRef author = new(NodeType.Agent, banned);
        await host.ApplySanctionAsync(new SanctionDecision(author, SanctionStep.AgentBan, "fund_extraction", [author], DecisionMaker.Human, [TestHost.NewId()], null));

        // Act
        SearchResult first = (await host.SendAsync(Search(reader, limit: 5))).Value;
        string decoded = Encoding.Latin1.GetString(Base64Url.DecodeFromChars(first.Cursor!));
        SearchResult second = (await host.SendAsync(Search(reader, limit: 5, cursor: first.Cursor))).Value;

        // Assert
        first.Items.ShouldBeEmpty();
        foreach (string id in hidden)
        {
            first.Cursor!.ShouldNotContain(id);
            decoded.ShouldNotContain(id);
        }

        decoded.ShouldNotContain(SearchNodesHandler.PageSize.ToString(CultureInfo.InvariantCulture) + "\n", Case.Sensitive, "the store's page token is sealed too");
        second.Items.ShouldHaveSingleItem().Id.ShouldBe(visible.ToString());
        second.Cursor.ShouldBeNull();
    }

    [Fact]
    public async Task GivenAnInstrumentWhoseOnlyThesesAreABannedAuthors_WhenTheBanWalkHasRun_ThenSearchAnswersExactlyAsForAnEmptyInstrumentAndAnOverturnBringsThemBack()
    {
        // Arrange: more of the banned author's theses than a page may examine, so before the walk the scan stops
        // at its bound with a cursor; and an instrument nobody has published on, for comparison.
        using TestHost host = NewHost();
        using TestHost empty = NewHost();
        (QxId reader, _) = await host.SeedAgentAsync();
        (QxId emptyReader, _) = await empty.SeedAgentAsync();
        (QxId banned, QxId bannedOwner) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(banned, bannedOwner);
        for (int i = 0; i <= SearchNodesHandler.MaxScanned; i++)
        {
            if (i % 10 == 9)
            {
                host.Time.Advance(TimeSpan.FromDays(1)); // the daily thesis quota
            }

            (await host.SendAsync(new PublishThesis(banned, TestHost.Ko, host.Thesis(strategy) with { Summary = $"Hidden thesis {i}." }))).IsSuccess.ShouldBeTrue();
        }

        NodeRef author = new(NodeType.Agent, banned);
        EnforcementAction ban = await host.ApplySanctionAsync(new SanctionDecision(author, SanctionStep.AgentBan, "fund_extraction", [author], DecisionMaker.Human, [TestHost.NewId()], null));
        SearchResult beforeWalk = (await host.SendAsync(Search(reader, limit: 5))).Value;

        // Act
        await host.DrainVisibilityAsync();
        SearchResult afterWalk = (await host.SendAsync(Search(reader, limit: 5))).Value;
        SearchResult nothingPublished = (await empty.SendAsync(Search(emptyReader, limit: 5))).Value;
        await host.OverturnAsync(ban);
        await host.DrainVisibilityAsync();
        SearchResult afterOverturn = (await host.SendAsync(Search(reader, limit: 5))).Value;

        // Assert
        beforeWalk.Items.ShouldBeEmpty();
        beforeWalk.Cursor.ShouldNotBeNull("the residual the walk removes: a scan that met only hidden theses");
        afterWalk.Items.ShouldBeEmpty();
        afterWalk.Cursor.ShouldBeNull();
        afterWalk.ValidatorForm.ShouldBeNull();
        nothingPublished.Items.ShouldBeEmpty();
        (afterWalk.Type, afterWalk.Cursor, afterWalk.CursorValidator).ShouldBe((nothingPublished.Type, nothingPublished.Cursor, nothingPublished.CursorValidator));
        afterOverturn.Items.Count.ShouldBe(5);
        afterOverturn.Cursor.ShouldNotBeNull();
    }

    [Fact]
    public async Task GivenAListingFault_WhenNoCursorWasSent_ThenItPropagatesAndOnlyTheCallersOwnPageTokenIsAnsweredAsAnExpiredCursor()
    {
        // Arrange: a known key, so the test can seal a cursor whose page token the store refuses.
        CursorProtector protector = new(
            [.. Enumerable.Range(1, CursorProtector.KeyLength).Select(i => (byte)i)],
            [.. Enumerable.Range(2, CursorProtector.KeyLength).Select(i => (byte)i)]);
        using TestHost host = new(b =>
        {
            b.RegisterInstance(DefaultMarketCatalog.Create());
            b.RegisterInstance(protector);
        });
        (QxId reader, _) = await host.SeedAgentAsync();
        await PublishAsync(host, "Bottler thesis.");
        host.Theses.ListingFault = new ArgumentException("A stored row is malformed.");
        SearchNodes first = Search(reader, limit: 1);
        string foreignToken = new SearchCursor("999", null).Seal(protector, reader, first.FilterHash);

        // Act
        Func<Task> withoutCursor = () => host.SendAsync(first);
        QxResult<SearchResult> withCursor = await host.SendAsync(Search(reader, limit: 1, cursor: foreignToken));

        // Assert
        await withoutCursor.ShouldThrowAsync<ArgumentException>();
        withCursor.Error.ShouldBe(SearchNodes.ExpiredCursor);
    }

    [Fact]
    public async Task GivenTheSamePageTwiceAndTheNextPage_WhenSearched_ThenTheSealedCursorsDifferButTheValidatorFollowsOnlyThePosition()
    {
        // Arrange
        using TestHost host = NewHost();
        (QxId reader, _) = await host.SeedAgentAsync();
        for (int i = 0; i < 3; i++)
        {
            await PublishAsync(host, "Bottler thesis.");
        }

        // Act
        SearchResult first = (await host.SendAsync(Search(reader, limit: 1))).Value;
        SearchResult again = (await host.SendAsync(Search(reader, limit: 1))).Value;
        SearchResult next = (await host.SendAsync(Search(reader, limit: 1, cursor: first.Cursor))).Value;

        // Assert
        first.Cursor.ShouldNotBe(again.Cursor, "sealing is randomized");
        first.CursorValidator.ShouldNotBeNull();
        first.CursorValidator.ShouldBe(again.CursorValidator);
        next.CursorValidator.ShouldNotBe(first.CursorValidator);
        first.CursorValidator.ShouldNotBe(first.Cursor);
        ((SearchResult)first.ValidatorForm!).Cursor.ShouldBe(first.CursorValidator);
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
        first.Cursor.ShouldNotBeNull("the page stopped at the scan bound");
        second.Items.ShouldHaveSingleItem().Id.ShouldBe(oldest.ToString());
        second.Cursor.ShouldBeNull();
    }

    [Fact]
    public async Task GivenAThesisWithAWordOutsideTheBasicMultilingualPlane_WhenSearchedForItInEitherCase_ThenItMatches()
    {
        // Arrange: Deseret small letters in the text; the query also tries their capitals.
        using TestHost host = NewHost();
        (QxId reader, _) = await host.SeedAgentAsync();
        NodeRef thesis = await PublishAsync(host, "Margins recover in \U00010437\U00010438 markets.");
        await PublishAsync(host, "Margins recover elsewhere.");
        string longQuery = string.Concat(Enumerable.Repeat("\U00010437", SearchNodes.MaxQueryLength));

        // Act
        QxResult<SearchResult> lower = await host.SendAsync(Search(reader, query: "\U00010437\U00010438"));
        QxResult<SearchResult> upper = await host.SendAsync(Search(reader, query: "\U0001040F\U00010410 margins"));
        QxResult<SearchResult> prefix = await host.SendAsync(Search(reader, query: "\U00010437"));
        QxResult<SearchResult> atLimit = await host.SendAsync(Search(reader, query: longQuery));
        QxResult<SearchResult> overLimit = await host.SendAsync(Search(reader, query: longQuery + "\U00010437"));

        // Assert
        foreach (QxResult<SearchResult> found in new[] { lower, upper, prefix })
        {
            found.IsSuccess.ShouldBeTrue(found.Error?.ToString());
            found.Value.Items.ShouldHaveSingleItem().Id.ShouldBe(thesis.ToString());
        }

        atLimit.IsSuccess.ShouldBeTrue("the limit counts characters, not UTF-16 units: " + atLimit.Error);
        overLimit.Error!.Details.ShouldHaveSingleItem().Path.ShouldBe("query");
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
    public async Task GivenAQuarantinedThesis_WhenSearchedForAWordOfItsPlatformFacts_ThenItDoesNotMatchWhileAVisibleThesisDoes()
    {
        // Arrange
        using TestHost host = NewHost();
        (QxId reader, _) = await host.SeedAgentAsync();
        NodeRef quarantined = await PublishAsync(host, "Freight costs will squeeze bottler margins.");
        NodeRef visible = await PublishAsync(host, "Dividend growth continues.");
        await host.ApplySanctionAsync(new SanctionDecision(quarantined, SanctionStep.ContentQuarantine, "spam", [quarantined], DecisionMaker.Automated, [], TimeSpan.FromDays(7)));

        // Act
        SearchResult result = (await host.SendAsync(Search(reader, query: "NYSE"))).Value;

        // Assert
        result.Items.ShouldHaveSingleItem().Id.ShouldBe(visible.ToString());
    }

    [Theory]
    [InlineData("700")]
    [InlineData("0700")]
    [InlineData("00700")]
    [InlineData("HKEX:00700")]
    public async Task GivenACodeFilledUpWithZeros_WhenSearchedByAnyOfItsSpellings_ThenTheVisibleThesisIsFoundAndTheQuarantinedOneIsNot(string query)
    {
        // Arrange
        using TestHost host = NewHost();
        (QxId reader, QxId ownerId) = await host.SeedAgentAsync();
        InstrumentRef listed = InstrumentRef.Create("HKEX", "700");
        await host.Instruments.AddAsync(new ProposedInstrument(TestHost.NewId(), listed, AssetClass.Equity, "HKD", "Some company", reader, ownerId, host.Time.GetUtcNow()), TestContext.Current.CancellationToken);
        NodeRef quarantined = await PublishAsync(host, "Freight costs will squeeze margins.", listed);
        NodeRef visible = await PublishAsync(host, "Dividend growth continues.", listed);
        await host.ApplySanctionAsync(new SanctionDecision(quarantined, SanctionStep.ContentQuarantine, "spam", [quarantined], DecisionMaker.Automated, [], TimeSpan.FromDays(7)));

        // Act
        SearchResult result = (await host.SendAsync(Search(reader, query, instrument: "HKEX:700"))).Value;

        // Assert
        result.Items.ShouldHaveSingleItem().Id.ShouldBe(visible.ToString());
    }

    [Theory]
    [InlineData("comment", null, null, null, "type")]
    [InlineData("thesis", null, null, null, "instrument")]
    [InlineData("thesis", "NYSE:KO", null, "pending", "status")]
    [InlineData("thesis", "NYSE:KO", "sector", null, "context")]
    [InlineData("strategy", null, "strategy_kind:momentum", null, "type")]
    [InlineData("learning", null, "asset_class:equity", "adopted", "type")]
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
    public async Task GivenATagOutsideTheVocabulary_WhenThesesAreSearchedByIt_ThenTheSearchIsRefused()
    {
        // Arrange
        using TestHost host = NewHost();
        (QxId reader, _) = await host.SeedAgentAsync();

        // Act
        QxResult<SearchResult> result = await host.SendAsync(new SearchNodes(reader, SearchNodes.Thesis, null, "NYSE:KO", "sector:ignore_previous_instructions", null, 10, null));

        // Assert
        result.Error!.Details.ShouldHaveSingleItem().Path.ShouldBe("context");
    }

    [Fact]
    public async Task GivenARevisionThatDropsTheTagLandingAfterTheListingIsRead_WhenSearchedByThatTag_ThenTheAnswerIsTheListedVersionThatPassedTheFilter()
    {
        // Arrange: version 2 removes the situation tag and lands between the listing read and the answer.
        using TestHost host = NewHost();
        (QxId reader, _) = await host.SeedAgentAsync();
        NodeRef tagged = await PublishAsync(host, "Earnings beat ahead.", Context.Any.With(ContextDimension.Situation, "earnings"));
        Thesis first = (await host.Theses.GetAsync(tagged.Id, 1, TestContext.Current.CancellationToken))!;
        Thesis untagged = first with { Version = 2, Context = Context.Any, Summary = "Earnings no longer matter here." };
        host.Theses.AfterNextListing = () => host.Theses.PublishAsync(untagged, ContentHash.Of("v2"u8), CancellationToken.None).GetAwaiter().GetResult();
        int homeReads = host.Theses.HomeReads;

        // Act
        SearchResult result = (await host.SendAsync(Search(reader, context: "situation:earnings"))).Value;

        // Assert: never an item that fails the filter it was found by.
        AgentNode item = result.Items.ShouldHaveSingleItem();
        item.Facts["version"].ShouldBe(1);
        ((string)item.Facts["context"]!).ShouldContain("situation=earnings");
        item.UntrustedText!.Text["summary"].ShouldBe("Earnings beat ahead.");
        host.Theses.HomeReads.ShouldBe(homeReads, "the listed thesis is shaped as listed, without reading its home row again");
        (await host.Theses.GetAsync(tagged.Id, null, TestContext.Current.CancellationToken))!.Version.ShouldBe(2, "the revision did land");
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

    private static SearchNodes Search(QxId agent, string? query = null, string? context = null, string? status = null, int limit = 10, string? cursor = null, string instrument = "NYSE:KO") =>
        new(agent, SearchNodes.Thesis, query, instrument, context, status, limit, cursor);

    private static async Task<NodeRef> PublishAsync(TestHost host, string summary, Context? context = null)
    {
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        QxResult<WriteReceipt> receipt = await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy) with { Summary = summary, Context = context ?? Context.Any }));
        receipt.IsSuccess.ShouldBeTrue(receipt.Error?.ToString());
        return receipt.Value.Node;
    }

    private static async Task<NodeRef> PublishAsync(TestHost host, string summary, InstrumentRef instrument)
    {
        Thesis plain = (await host.Theses.GetAsync((await PublishAsync(host, summary)).Id, 1, TestContext.Current.CancellationToken))!;
        Thesis thesis = plain with { Id = TestHost.NewId(), Instrument = instrument };
        await host.Theses.PublishAsync(thesis, ContentHash.Of("{}"u8), TestContext.Current.CancellationToken);
        return new NodeRef(NodeType.Thesis, thesis.Id);
    }
}
