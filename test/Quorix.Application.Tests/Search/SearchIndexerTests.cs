// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Quorix.Application.Configuration;
using Quorix.Application.Content;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Features.ReplayAcceptedWrite;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Search;
using Quorix.Application.Tests.Fakes;
using Quorix.Application.Writes;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.Application.Tests.Search;

/// <summary>What the search index holds for an item, that the last writer leaves the latest version, and the worker step.</summary>
public sealed class SearchIndexerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAPublishedThesis_WhenTheWorkerReplaysIt_ThenItIsListedUnderItsWordsWithVocabularyTagsOnly()
    {
        // Arrange
        using TestHost host = new(b => b.RegisterInstance(new MarketCatalog
        {
            Vocabulary = System.Collections.Immutable.ImmutableDictionary<ContextDimension, System.Collections.Immutable.ImmutableArray<string>>.Empty.Add(ContextDimension.Sector, ["energy"]),
        }));
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        ThesisContent content = host.Thesis(await host.SeedStrategyAsync(agentId, ownerId)) with
        {
            Summary = "The refinery margin widens.",
            Body = "Bodytext is not searched.",
            Context = Context.Any.With(ContextDimension.Sector, "energy", "my_own_tag").With(ContextDimension.Horizon, "weeks"),
        };
        WriteReceipt receipt = (await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, content))).Value;
        (await RowsAsync(host, "refinery")).ShouldBeEmpty("the publish itself writes nothing to the index");

        // Act
        QxResult<ReplayOutcome> outcome = await host.SendAsync(new ReplayAcceptedWrite(host.Accepted.Enqueued.Single().Message));

        // Assert
        outcome.Value.ShouldBe(ReplayOutcome.Completed);
        SearchEntry expected = new(receipt.Node, 1, agentId, TestHost.Ko, Context.Any.With(ContextDimension.Sector, "energy"), SearchIndexer.VocabularyOf(host.Root.Resolve<InstrumentDirectory>()));
        foreach (string word in new[] { "ko", "refinery", "margin", "widens" })
        {
            (await RowsAsync(host, word)).ShouldHaveSingleItem().Entry.ShouldBe(expected, word);
        }

        (await RowsAsync(host, "the")).ShouldBeEmpty();
        (await RowsAsync(host, "bodytext")).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenASymbolThatIsACommonWord_WhenThesesAreIndexed_ThenOnlyTheThesisOnThatSymbolIsListedUnderIt()
    {
        // Arrange
        using TestHost host = new();
        NodeRef published = (await PublishAsync(host)).Node;
        Thesis onKo = (await host.Theses.GetAsync(published.Id, null, Ct))! with { Id = TestHost.NewId(), Summary = "It has a moat." };
        Thesis onIt = onKo with { Id = TestHost.NewId(), Instrument = InstrumentRef.Create("NYSE", "IT") };

        // Act
        foreach (Thesis thesis in (Thesis[])[onKo, onIt])
        {
            await host.Theses.PublishAsync(thesis, ContentHash.Of("it"u8), Ct);
            await IndexAsync(host, new NodeRef(NodeType.Thesis, thesis.Id));
        }

        // Assert
        (await RowsAsync(host, "it")).ShouldHaveSingleItem().Entry!.Node.Id.ShouldBe(onIt.Id);
        (await RowsAsync(host, "has")).ShouldBeEmpty();
        (await RowsAsync(host, "moat")).Count.ShouldBe(2);
    }

    [Theory]
    [InlineData("THE-AND-BRK-IT-ON.A")]
    [InlineData("IT-IT-BRK")]
    [InlineData("IT-IT")]
    public async Task GivenASymbolOfSeveralCommonWords_WhenItIsIndexed_ThenOnlyItsOtherWordsAreListed(string symbol)
    {
        // Arrange: an author may write any symbol the catalog does not list.
        using TestHost host = new();
        NodeRef published = (await PublishAsync(host)).Node;
        Thesis thesis = (await host.Theses.GetAsync(published.Id, null, Ct))! with { Id = TestHost.NewId(), Instrument = InstrumentRef.Create("NYSE", symbol) };

        // Act
        await host.Theses.PublishAsync(thesis, ContentHash.Of("it"u8), Ct);
        await IndexAsync(host, new NodeRef(NodeType.Thesis, thesis.Id));

        // Assert
        (await RowsAsync(host, "brk")).Count.ShouldBe(symbol.Contains("BRK", StringComparison.Ordinal) ? 1 : 0);
        foreach (string common in (string[])["the", "and", "it", "on", "a"])
        {
            (await RowsAsync(host, common)).ShouldBeEmpty(common);
        }
    }

    [Fact]
    public async Task GivenAReplayOnTheRequestPath_WhenItCompletes_ThenItLeavesTheIndexToTheQueue()
    {
        // The API replays a write itself when a client repeats a request that stopped half way.
        HookedSearchWordStore index = new();
        using TestHost host = Host(index);
        AcceptedWrite message = await PublishAsync(host);

        (await host.SendAsync(new ReplayAcceptedWrite(message, Requeue: false))).Value.ShouldBe(ReplayOutcome.Completed);
        index.Saves.ShouldBe(0);

        (await host.SendAsync(new ReplayAcceptedWrite(message))).Value.ShouldBe(ReplayOutcome.Completed);
        index.Saves.ShouldBe(1);
    }

    [Fact]
    public async Task GivenTheIndexFails_WhenTheMessageIsRedelivered_ThenThePublishWasAlreadyWholeAndIsNotRepeated()
    {
        // Arrange
        HookedSearchWordStore index = new() { AfterSave = (_, _) => throw new IOException("Storage is unavailable.") };
        using TestHost host = Host(index);
        AcceptedWrite message = await PublishAsync(host);
        int edges = host.Edges.All.Count;

        // Act
        await Should.ThrowAsync<IOException>(() => host.SendAsync(new ReplayAcceptedWrite(message)));
        (int Versions, int Log, int Edges) stored = (host.Theses.AllVersions.Count, host.Log.All.Count, host.Edges.All.Count);
        index.AfterSave = null;
        QxResult<ReplayOutcome> again = await host.SendAsync(new ReplayAcceptedWrite(message));

        // Assert
        stored.ShouldBe((1, 1, edges));
        again.Value.ShouldBe(ReplayOutcome.Completed);
        (host.Theses.AllVersions.Count, host.Log.All.Count, host.Edges.All.Count).ShouldBe((1, 1, edges));
        (await RowsAsync(host, "volume")).Count.ShouldBe(1);
    }

    [Fact]
    public async Task GivenANewVersionLandsWhileAnOldOneIsIndexed_WhenTheCallReturns_ThenTheRowsAreTheNewVersions()
    {
        // Arrange: the second version is stored right after the first one's rows were written.
        HookedSearchWordStore index = new();
        using TestHost host = Host(index);
        Strategy first = Strategy("Carry with sterling pairs.");
        await host.Strategies.PublishAsync(first, ContentHash.Of("1"u8), Ct);
        Strategy second = first.Revise(s => s with { Summary = "Momentum in copper futures." }, host.Time.GetUtcNow());
        index.AfterSave = (_, saves) => saves == 1 ? host.Strategies.PublishAsync(second, ContentHash.Of("2"u8), Ct) : Task.CompletedTask;

        // Act
        bool indexed = await IndexAsync(host, new NodeRef(NodeType.Strategy, first.Id));

        // Assert
        indexed.ShouldBeTrue();
        index.Saves.ShouldBe(2);
        (await RowsAsync(host, "copper")).Count.ShouldBe(1);
    }

    [Fact]
    public async Task GivenAnOlderWriterThatStopsAfterItsRows_WhenANewerOneWasAhead_ThenTheRowsStayTheNewVersions()
    {
        // Arrange: the second version is stored and indexed between the first writer's read and its write, and the first
        // writer fails before it reads the version again.
        HookedSearchWordStore index = new();
        using TestHost host = new(b =>
        {
            b.RegisterInstance(index).As<ISearchWordStore>();
            b.RegisterInstance(new MarketCatalog
            {
                Vocabulary = System.Collections.Immutable.ImmutableDictionary<ContextDimension, System.Collections.Immutable.ImmutableArray<string>>.Empty.Add(ContextDimension.Sector, ["energy"]),
            });
        });
        index.Inner = host.SearchWords;
        Strategy first = Strategy("Carry with sterling pairs.");
        await host.Strategies.PublishAsync(first, ContentHash.Of("1"u8), Ct);
        NodeRef node = new(NodeType.Strategy, first.Id);
        index.BeforeSave = async entry =>
        {
            if (entry.Version == 1)
            {
                await host.Strategies.PublishAsync(first.Revise(s => s with { Context = Context.Any.With(ContextDimension.Sector, "energy") }, host.Time.GetUtcNow()), ContentHash.Of("2"u8), Ct);
                await IndexAsync(host, node);
            }
        };
        index.AfterSave = (entry, _) => entry.Version == 1 ? throw new IOException("Storage is unavailable.") : Task.CompletedTask;

        // Act
        await Should.ThrowAsync<IOException>(() => IndexAsync(host, node));

        // Assert
        SearchEntry entry = (await RowsAsync(host, "sterling")).ShouldHaveSingleItem().Entry.ShouldNotBeNull();
        entry.Version.ShouldBe(2);
        entry.Context[ContextDimension.Sector].ShouldBe(["energy"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenTheLatestVersionIsMissing_WhenAnOlderOneIsReplayed_ThenTheMessageIsNotCompleted(bool lostDuringTheWrite)
    {
        // Arrange: the message's own version is intact.
        HookedSearchWordStore index = new();
        using TestHost host = Host(index);
        AcceptedWrite message = await PublishAsync(host);
        host.Theses.HeadLost = id => id == message.Node.Id && (!lostDuringTheWrite || index.Saves > 0);

        QxResult<ReplayOutcome> outcome = await host.SendAsync(new ReplayAcceptedWrite(message));

        outcome.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.DataIntegrity);
    }

    [Fact]
    public async Task GivenALatestVersionThatCannotBeRead_WhenItIsIndexed_ThenTheErrorNamesTheNodeAndTypeAndHoldsNoStoredText()
    {
        // The queue worker logs the whole exception, inner ones included.
        using TestHost host = new();
        Strategy damaged = Strategy("Carry with sterling pairs.");
        await host.Strategies.PublishAsync(damaged, ContentHash.Of("1"u8), Ct);
        host.Strategies.FailReadOf = (damaged.Id, new FormatException("'Carry with sterling pairs' is not a tag."));
        NodeRef node = new(NodeType.Strategy, damaged.Id);

        string logged = (await Should.ThrowAsync<SearchItemUnreadableException>(() => IndexAsync(host, node))).ToString();

        logged.ShouldContain(node.ToString());
        logged.ShouldContain(nameof(FormatException));
        logged.ShouldNotContain("sterling");
    }

    [Fact]
    public async Task GivenAVersionInEveryRound_WhenTheItemIsIndexed_ThenItGivesUpAfterThreeRounds()
    {
        HookedSearchWordStore index = new();
        using TestHost host = Host(index);
        Strategy latest = Strategy("Carry with sterling pairs.");
        await host.Strategies.PublishAsync(latest, ContentHash.Of("1"u8), Ct);
        index.AfterSave = async (_, _) =>
        {
            latest = latest.Revise(s => s, host.Time.GetUtcNow());
            await host.Strategies.PublishAsync(latest, ContentHash.Of("n"u8), Ct);
        };

        await Should.ThrowAsync<InvalidOperationException>(() => IndexAsync(host, new NodeRef(NodeType.Strategy, latest.Id)));

        index.Saves.ShouldBe(SearchIndexer.MaxRounds);
    }

    [Fact]
    public async Task GivenALearningAndAnAbsentNode_WhenTheyAreIndexed_ThenTheLearningIsFoundByItsStatementAndTheOtherIsReportedAbsent()
    {
        using TestHost host = new();
        Learning learning = new(TestHost.NewId(), TestHost.NewId(), TestHost.NewId(), Context.Any, "Inventories above a five-year high.", new ParameterAdjustment(StrategyParameter.MaxWeightPct, new MetricValue(-1_000_000)), LearningDirection.Conservative, [TestHost.NewId()], host.Time.GetUtcNow());
        await host.Learnings.PublishAsync(learning, ContentHash.Of("l"u8), Ct);

        (await IndexAsync(host, new NodeRef(NodeType.Learning, learning.Id))).ShouldBeTrue();
        (await IndexAsync(host, new NodeRef(NodeType.Thesis, TestHost.NewId()))).ShouldBeFalse();

        (await RowsAsync(host, "inventories")).ShouldHaveSingleItem().Entry!.AgentId.ShouldBe(learning.AgentId);
    }

    [Fact]
    public void GivenAnItemWithMoreWordsThanTheLimit_WhenItsDocumentIsBuilt_ThenItHoldsTheFirstOnesOnly()
    {
        string summary = string.Join(' ', Enumerable.Range(0, 300).Select(i => $"the w{i}"));

        SearchDocument document = SearchDocument.Of(Strategy(summary));

        document.Words.Length.ShouldBe(SearchDocument.MaxWords);
        document.Words[..4].ShouldBe(["copper", "carry", "w0", "w1"]);
    }

    private static TestHost Host(HookedSearchWordStore index)
    {
        TestHost host = new(b => b.RegisterInstance(index).As<ISearchWordStore>());
        index.Inner = host.SearchWords;
        return host;
    }

    private static async Task<AcceptedWrite> PublishAsync(TestHost host)
    {
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        QxResult<WriteReceipt> published = await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(await host.SeedStrategyAsync(agentId, ownerId))));
        published.IsSuccess.ShouldBeTrue(published.Error?.ToString());
        return host.Accepted.Enqueued.Single().Message;
    }

    private static Strategy Strategy(string summary) =>
        new(TestHost.NewId(), 1, TestHost.NewId(), TestHost.NewId(), "Copper", "carry", summary, "{}", Context.Any, null, [], TestHost.Start, null);

    private static async Task<bool> IndexAsync(TestHost host, NodeRef node)
    {
        await using ILifetimeScope scope = host.Root.BeginLifetimeScope();
        return await scope.Resolve<SearchIndexer>().IndexAsync(node, Ct);
    }

    private static Task<IReadOnlyList<SearchRow>> RowsAsync(TestHost host, string word) => host.SearchWords.ListAsync(SearchWords.Key(word), null, 100, Ct);
}
