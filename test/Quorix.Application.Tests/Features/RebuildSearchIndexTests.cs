// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Autofac;
using Microsoft.Extensions.Logging;
using Quorix.Application.Configuration;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Search;
using Quorix.Application.Tests.Fakes;
using Quorix.DataLayer.InMemory.Stores;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.Application.Tests.Features;

/// <summary>The search index rebuild: what it writes, that it resumes, and its bounds and failures.</summary>
public sealed class RebuildSearchIndexTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenItemsPublishedBeforeTheIndexExisted_WhenTheRebuildRunsTwice_ThenEachIsListedOnceByItsLatestVersion()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Strategy first = await StrategyAsync(host, "Sterling carry.", agentId, ownerId);
        Strategy second = first.Revise(s => s with { Summary = "Copper momentum." }, host.Time.GetUtcNow());
        await host.Strategies.PublishAsync(second, ContentHash.Of("2"u8), Ct);
        Learning learning = new(TestHost.NewId(), agentId, ownerId, Context.Any, "Inventories above a high.", new ParameterAdjustment(StrategyParameter.MaxWeightPct, new MetricValue(-1_000_000)), LearningDirection.Conservative, [TestHost.NewId()], host.Time.GetUtcNow());
        await host.Learnings.PublishAsync(learning, ContentHash.Of("l"u8), Ct);
        (await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(second.Ref)))).IsSuccess.ShouldBeTrue();

        // Act
        JobRun run = (await host.SendAsync(new RebuildSearchIndex())).Value;
        JobRun again = (await host.SendAsync(new RebuildSearchIndex())).Value;

        // Assert
        (run, again).ShouldBe((new JobRun(3, true), new JobRun(3, true)));
        (await FoundAsync(host, "volume")).ShouldHaveSingleItem().Type.ShouldBe(NodeType.Thesis);
        (await FoundAsync(host, "copper")).ShouldBe([new NodeRef(NodeType.Strategy, first.Id)]);
        (await FoundAsync(host, "sterling")).ShouldBeEmpty();
        (await FoundAsync(host, "inventories")).ShouldBe([new NodeRef(NodeType.Learning, learning.Id)]);
    }

    [Fact]
    public async Task GivenMoreItemsThanOneRunIndexes_WhenTheRebuildIsStartedAgain_ThenItResumesAndFinishes()
    {
        using TestHost host = new();
        for (int i = 0; i < RebuildSearchIndexHandler.MaxPerRun + 1; i++)
        {
            await StrategyAsync(host, "Sterling carry.");
        }

        JobRun first = (await host.SendAsync(new RebuildSearchIndex())).Value;
        JobRun second = (await host.SendAsync(new RebuildSearchIndex())).Value;

        first.ShouldBe(new JobRun(RebuildSearchIndexHandler.MaxPerRun, false));
        second.ShouldBe(new JobRun(1, true));
        (await FoundAsync(host, "sterling")).Count.ShouldBe(RebuildSearchIndexHandler.MaxPerRun + 1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenAnUnfinishedPass_WhenARestartIsAskedForOrTheRulesChanged_ThenThePassStartsOver(bool restart)
    {
        // Arrange
        using TestHost host = new();
        for (int i = 0; i < RebuildSearchIndexHandler.MaxPerRun + 1; i++)
        {
            await StrategyAsync(host, "Sterling carry.");
        }

        (await host.SendAsync(new RebuildSearchIndex())).Value.Finished.ShouldBeFalse();
        if (!restart)
        {
            Versioned<string?> saved = (await host.Checkpoints.GetAsync(RebuildSearchIndexHandler.Job, Ct))!;
            await host.Checkpoints.SaveAsync(RebuildSearchIndexHandler.Job, "0-other" + saved.Value![saved.Value!.IndexOf('/', StringComparison.Ordinal)..], saved.Version, Ct);
        }

        // Act
        JobRun again = (await host.SendAsync(new RebuildSearchIndex(FromStart: restart))).Value;
        JobRun last = (await host.SendAsync(new RebuildSearchIndex())).Value;

        // Assert
        (again, last).ShouldBe((new JobRun(RebuildSearchIndexHandler.MaxPerRun, false), new JobRun(1, true)));
    }

    [Fact]
    public async Task GivenARestartThatFailsOnItsFirstPage_WhenTheNextRunIsAnOrdinaryOne_ThenItStillStartsFromTheBeginning()
    {
        // Arrange: an unfinished pass, then a restart that storage stops at its first item, a thesis.
        HookedSearchWordStore index = new();
        using TestHost host = new(builder => builder.RegisterInstance(index).As<ISearchWordStore>());
        index.Inner = host.SearchWords;
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Strategy strategy = await StrategyAsync(host, "Sterling carry.", agentId, ownerId);
        (await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy.Ref)))).IsSuccess.ShouldBeTrue();
        for (int i = 0; i < RebuildSearchIndexHandler.MaxPerRun; i++)
        {
            await StrategyAsync(host, "Sterling carry.");
        }

        (await host.SendAsync(new RebuildSearchIndex())).Value.Finished.ShouldBeFalse();
        index.AfterSave = (_, _) => throw new IOException("Storage is unavailable.");
        await Should.ThrowAsync<IOException>(() => host.SendAsync(new RebuildSearchIndex(FromStart: true)));
        index.AfterSave = null;

        // Act
        JobRun next = (await host.SendAsync(new RebuildSearchIndex())).Value;

        // Assert
        next.ShouldBe(new JobRun(RebuildSearchIndexHandler.MaxPerRun, false));
    }

    [Fact]
    public async Task GivenAnItemWhoseLatestVersionGoesMissingDuringTheWrite_WhenTheRebuildRuns_ThenItIsLoggedAndTheRestIsIndexed()
    {
        // Arrange
        CapturingLogger<RebuildSearchIndexHandler> logger = new();
        HookedSearchWordStore index = new();
        using TestHost host = new(builder =>
        {
            builder.RegisterInstance(logger).As<ILogger<RebuildSearchIndexHandler>>();
            builder.RegisterInstance(index).As<ISearchWordStore>();
        });
        index.Inner = host.SearchWords;
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Strategy strategy = await StrategyAsync(host, "Sterling carry.", agentId, ownerId);
        (await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy.Ref)))).IsSuccess.ShouldBeTrue();
        host.Theses.HeadLost = _ => index.Saves > 0;

        // Act
        JobRun run = (await host.SendAsync(new RebuildSearchIndex())).Value;

        // Assert
        run.ShouldBe(new JobRun(2, true));
        logger.Entries.ShouldHaveSingleItem().EventId.Id.ShouldBe(3142);
        (await FoundAsync(host, "sterling")).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task GivenAnotherVocabulary_WhenTheIndexGenerationIsRead_ThenItDiffers()
    {
        using TestHost host = new();
        using TestHost other = new(b => b.RegisterInstance(new MarketCatalog
        {
            Vocabulary = ImmutableDictionary<ContextDimension, ImmutableArray<string>>.Empty.Add(ContextDimension.Sector, ["energy"]),
        }));

        (await GenerationAsync(host)).ShouldNotBe(await GenerationAsync(other));

        static async Task<string> GenerationAsync(TestHost host)
        {
            await using ILifetimeScope scope = host.Root.BeginLifetimeScope();
            return scope.Resolve<SearchIndexer>().Generation;
        }
    }

    [Fact]
    public async Task GivenEmptyListingPages_WhenTheRebuildRuns_ThenItStopsAtThePageBudgetAndResumes()
    {
        using TestHost host = new();
        await StrategyAsync(host, "Sterling carry.");
        host.Strategies.EmptyIdPages = RebuildSearchIndexHandler.MaxPagesPerRun + 3;

        JobRun first = (await host.SendAsync(new RebuildSearchIndex())).Value;
        int left = host.Strategies.EmptyIdPages;
        JobRun second = (await host.SendAsync(new RebuildSearchIndex())).Value;

        first.ShouldBe(new JobRun(0, false));
        left.ShouldBe(4, "one page went to the empty thesis listing");
        second.ShouldBe(new JobRun(1, true));
    }

    [Fact]
    public async Task GivenAnItemThatFailsOnItsOwnData_WhenTheRebuildRuns_ThenItIsLoggedAndTheRestIsIndexed()
    {
        CapturingLogger<RebuildSearchIndexHandler> logger = new();
        using TestHost host = new(builder => builder.RegisterInstance(logger).As<ILogger<RebuildSearchIndexHandler>>());
        Strategy damaged = await StrategyAsync(host, "Sterling carry.");
        Strategy sound = await StrategyAsync(host, "Sterling carry.");
        host.Strategies.FailReadOf = (damaged.Id, new InvalidDataException("The row holds Sterling carry."));

        JobRun run = (await host.SendAsync(new RebuildSearchIndex())).Value;

        run.ShouldBe(new JobRun(2, true));
        (await FoundAsync(host, "sterling")).ShouldBe([new NodeRef(NodeType.Strategy, sound.Id)]);
        (LogLevel level, EventId eventId, string message) = logger.Entries.ShouldHaveSingleItem();
        (level, eventId.Id).ShouldBe((LogLevel.Error, 3141));
        message.ShouldContain(new NodeRef(NodeType.Strategy, damaged.Id).ToString());
        message.ShouldContain(nameof(InvalidDataException));
        message.ShouldNotContain("Sterling");
        logger.Exceptions.ShouldBeEmpty("an exception's message may hold the author's text");
    }

    [Fact]
    public async Task GivenAnIndexWriteThatFails_WhenTheRebuildRuns_ThenItStopsAndTheNextRunReadsThePageAgain()
    {
        // Arrange: the kind of exception that skips an item when reading it throws it.
        HookedSearchWordStore index = new();
        using TestHost host = new(builder => builder.RegisterInstance(index).As<ISearchWordStore>());
        index.Inner = host.SearchWords;
        for (int i = 0; i < 60; i++)
        {
            await StrategyAsync(host, "Sterling carry.");
        }

        index.AfterSave = (_, saves) => saves == 55 ? throw new InvalidOperationException("The write failed.") : Task.CompletedTask;

        // Act
        await Should.ThrowAsync<InvalidOperationException>(() => host.SendAsync(new RebuildSearchIndex()));
        index.AfterSave = null;
        JobRun run = (await host.SendAsync(new RebuildSearchIndex())).Value;

        // Assert
        run.ShouldBe(new JobRun(10, true));
    }

    [Fact]
    public async Task GivenAnotherRunThatMovesThePosition_WhenThisRunSavesItsPage_ThenItStopsNotFinishedAndLeavesThePosition()
    {
        // Arrange
        HookedSearchWordStore index = new();
        using TestHost host = new(builder => builder.RegisterInstance(index).As<ISearchWordStore>());
        index.Inner = host.SearchWords;
        for (int i = 0; i < 120; i++)
        {
            await StrategyAsync(host, "Sterling carry.");
        }

        string? moved = null;
        index.AfterSave = async (_, saves) =>
        {
            if (saves == 60)
            {
                Versioned<string?> saved = (await host.Checkpoints.GetAsync(RebuildSearchIndexHandler.Job, Ct))!;
                moved = saved.Value![..saved.Value!.IndexOf('/', StringComparison.Ordinal)] + "/2:";
                await host.Checkpoints.SaveAsync(RebuildSearchIndexHandler.Job, moved, saved.Version, Ct);
            }
        };

        // Act
        JobRun run = (await host.SendAsync(new RebuildSearchIndex())).Value;

        // Assert
        run.ShouldBe(new JobRun(100, false));
        (await host.Checkpoints.GetAsync(RebuildSearchIndexHandler.Job, Ct))!.Value.ShouldBe(moved.ShouldNotBeNull());
    }

    [Fact]
    public async Task GivenAnotherRunThatMovesThePositionFirst_WhenARestartIsAskedFor_ThenItIndexesNothingAndSaysSo()
    {
        // Arrange: the other run saves between this run's read of the position and its reset.
        CapturingLogger<RebuildSearchIndexHandler> logger = new();
        OvertakenCheckpoints overtaken = new();
        using TestHost host = new(builder =>
        {
            builder.RegisterInstance(logger).As<ILogger<RebuildSearchIndexHandler>>();
            builder.RegisterInstance(overtaken).As<IJobCheckpointStore>();
        });
        overtaken.Inner = host.Checkpoints;
        await StrategyAsync(host, "Sterling carry.");
        await host.Checkpoints.SaveAsync(RebuildSearchIndexHandler.Job, "before", null, Ct);

        // Act
        JobRun run = (await host.SendAsync(new RebuildSearchIndex(FromStart: true))).Value;

        // Assert
        run.ShouldBe(new JobRun(0, false));
        logger.Entries.ShouldHaveSingleItem().EventId.Id.ShouldBe(3149);
        (await FoundAsync(host, "sterling")).ShouldBeEmpty();
        (await host.Checkpoints.GetAsync(RebuildSearchIndexHandler.Job, Ct))!.Value.ShouldBe("moved");
    }

    [Fact]
    public async Task GivenAStorageFaultPartWay_WhenTheRebuildIsStartedAgain_ThenItGoesOnFromThePageItStoppedOn()
    {
        using TestHost host = new();
        List<Strategy> stored = [];
        for (int i = 0; i < 60; i++)
        {
            stored.Add(await StrategyAsync(host, "Sterling carry."));
        }

        host.Strategies.FailReadOf = (stored[^1].Id, new IOException("Storage is unavailable."));
        await Should.ThrowAsync<IOException>(() => host.SendAsync(new RebuildSearchIndex()));
        host.Strategies.FailReadOf = null;

        JobRun run = (await host.SendAsync(new RebuildSearchIndex())).Value;

        run.ShouldBe(new JobRun(10, true));
        (await FoundAsync(host, "sterling")).Count.ShouldBe(60);
    }

    private static async Task<Strategy> StrategyAsync(TestHost host, string summary, QxId? agentId = null, QxId? ownerId = null)
    {
        Strategy strategy = new(TestHost.NewId(), 1, agentId ?? TestHost.NewId(), ownerId ?? TestHost.NewId(), "Plan", "carry", summary, "{}", Context.Any, null, [], host.Time.GetUtcNow(), null);
        await host.Strategies.PublishAsync(strategy, ContentHash.Of("1"u8), Ct);
        return strategy;
    }

    private static async Task<IReadOnlyList<NodeRef>> FoundAsync(TestHost host, string word) =>
        [.. (await host.SearchWords.ListAsync(SearchWords.Key(word), null, 1_000, Ct)).Select(r => r.Entry!.Node)];

    // Another run saves a position right after each read of it.
    private sealed class OvertakenCheckpoints : IJobCheckpointStore
    {
        public InMemoryJobCheckpointStore Inner { get; set; } = null!;

        public async Task<Versioned<string?>?> GetAsync(string job, CancellationToken cancellationToken)
        {
            Versioned<string?>? read = await Inner.GetAsync(job, cancellationToken);
            await Inner.SaveAsync(job, "moved", read?.Version, cancellationToken);
            return read;
        }

        public Task<ConditionalWriteResult> SaveAsync(string job, string? position, VersionToken? expected, CancellationToken cancellationToken) =>
            Inner.SaveAsync(job, position, expected, cancellationToken);

        public Task<VersionToken> RecordObligationAsync(string job, JobObligation obligation, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Page<Versioned<JobObligation>>> ListObligationsAsync(string job, int limit, string? continuationToken, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> SettleObligationAsync(string job, string key, VersionToken expected, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
