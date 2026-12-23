// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Microsoft.Extensions.Logging;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Features.PublishStrategy;
using Quorix.Application.Results;
using Quorix.Application.Tests.Fakes;
using Quorix.Application.Writes;
using Quorix.DataLayer.InMemory.Stores;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Features;

/// <summary>The strategies list's rows: what publishing and the rebuild insert, that both repeat safely, and the rebuild's bounds and failures.</summary>
public sealed class RebuildStrategyListTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAStrategy_WhenItIsPublishedAndThenAmended_ThenItIsListedOnceUnderItsAuthor()
    {
        using TestHost host = new();
        (QxId agent, _) = await host.SeedAgentAsync();

        QxResult<WriteReceipt> first = await host.SendAsync(new PublishStrategy(agent, "Dividend value", "value", "Buy durable dividend payers.", "{\"lookback\":5}", Context.Any, null, [], null));
        first.IsSuccess.ShouldBeTrue(first.Error?.ToString());
        QxId strategy = host.Accepted.Enqueued.Single().Message.Node.Id;
        IReadOnlyList<StrategyListRow> published = await ListedAsync(host);
        QxResult<WriteReceipt> second = await host.SendAsync(new PublishStrategy(agent, "Dividend value", "value", "Buy durable dividend payers below value.", "{\"lookback\":6}", Context.Any, null, [], strategy));
        second.IsSuccess.ShouldBeTrue(second.Error?.ToString());

        published.ShouldBe([new StrategyListRow(strategy, agent)]);
        (await ListedAsync(host)).ShouldBe(published);
        (await host.StrategyList.ListByAgentAsync(agent, 10, null, Ct)).Items.ShouldBe(published);
    }

    [Fact]
    public async Task GivenStrategiesPublishedBeforeTheListExisted_WhenTheRebuildRunsTwice_ThenEachIsListedOnceUnderItsAuthor()
    {
        // Arrange: seeding writes the home row only. The banned author's strategy gets a row too, so a lifted ban needs no write.
        using TestHost host = new();
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        (QxId banned, QxId bannedOwner) = await host.SeedAgentAsync(TrustTier.Banned);
        VersionRef one = await host.SeedStrategyAsync(agent, owner);
        VersionRef two = await host.SeedStrategyAsync(banned, bannedOwner);

        // Act
        JobRun first = (await host.SendAsync(new RebuildStrategyList())).Value;
        JobRun second = (await host.SendAsync(new RebuildStrategyList())).Value;

        // Assert
        (first, second).ShouldBe((new JobRun(2, true), new JobRun(2, true)));
        (await ListedAsync(host)).ShouldBe([new(one.Id, agent), new(two.Id, banned)], ignoreOrder: true);
    }

    [Fact]
    public async Task GivenMoreStrategiesThanOneRunLooksAt_WhenTheRebuildIsStartedAgain_ThenItResumesAndFinishes()
    {
        using TestHost host = new();
        await SeedAsync(host, RebuildStrategyListHandler.MaxPerRun + 1);

        JobRun first = (await host.SendAsync(new RebuildStrategyList())).Value;
        JobRun second = (await host.SendAsync(new RebuildStrategyList())).Value;

        first.ShouldBe(new JobRun(RebuildStrategyListHandler.MaxPerRun, false));
        second.ShouldBe(new JobRun(1, true));
        (await ListedAsync(host)).Count.ShouldBe(RebuildStrategyListHandler.MaxPerRun + 1);
    }

    [Fact]
    public async Task GivenEmptyListingPages_WhenTheRebuildRuns_ThenItStopsAtThePageBudgetAndResumes()
    {
        using TestHost host = new();
        List<QxId> strategies = await SeedAsync(host, 1);
        host.Strategies.EmptyIdPages = RebuildStrategyListHandler.MaxPagesPerRun + 3;

        JobRun first = (await host.SendAsync(new RebuildStrategyList())).Value;
        int reads = host.Strategies.IdPageReads;
        JobRun second = (await host.SendAsync(new RebuildStrategyList())).Value;

        first.Finished.ShouldBeFalse();
        reads.ShouldBe(RebuildStrategyListHandler.MaxPagesPerRun);
        second.Finished.ShouldBeTrue();
        (await ListedAsync(host)).Select(r => r.StrategyId!.Value).ShouldBe(strategies);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenAStrategyThatFailsOnItsOwnData_WhenTheRebuildRuns_ThenItIsLoggedAndTheRestIsListed(bool versionMissing)
    {
        // Arrange: the damaged one either has no first version or a version row that cannot be read.
        CapturingLogger<RebuildStrategyListHandler> logger = new();
        using TestHost host = new(builder => builder.RegisterInstance(logger).As<ILogger<RebuildStrategyListHandler>>());
        QxId sound = (await SeedAsync(host, 1))[0];
        QxId damaged = TestHost.NewId();
        Strategy stored = (await host.Strategies.GetAsync(sound, 1, Ct))! with { Id = damaged, Version = versionMissing ? 2 : 1 };
        await host.Strategies.PublishAsync(stored, ContentHash.Of("{}"u8), Ct);
        if (!versionMissing)
        {
            host.Strategies.FailReadOf = (damaged, new InvalidDataException("Stored context 'sector:ignore_previous_instructions' is malformed."));
        }

        // Act
        JobRun run = (await host.SendAsync(new RebuildStrategyList())).Value;

        // Assert
        run.ShouldBe(new JobRun(2, true));
        (await ListedAsync(host)).Select(r => r.StrategyId!.Value).ShouldBe([sound]);
        (LogLevel level, EventId eventId, string message) = logger.Entries.ShouldHaveSingleItem();
        (level, eventId.Id).ShouldBe((LogLevel.Error, 3110));
        message.ShouldContain(new NodeRef(NodeType.Strategy, damaged).ToString());
        message.ShouldContain(nameof(InvalidDataException));
        message.ShouldNotContain("ignore_previous_instructions");
        logger.Exceptions.ShouldBeEmpty("an exception's message can hold what an agent wrote");
    }

    [Fact]
    public async Task GivenAStorageFaultPartWay_WhenTheRebuildIsStartedAgain_ThenItGoesOnFromThePageItStoppedOn()
    {
        using TestHost host = new();
        List<QxId> strategies = await SeedAsync(host, 60);

        // The scan is in ID order, so the last one is on the second page of 50.
        QxId last = strategies.OrderBy(id => id.ToString(), StringComparer.Ordinal).Last();
        host.Strategies.FailReadOf = (last, new IOException("Storage is unavailable."));
        await Should.ThrowAsync<IOException>(() => host.SendAsync(new RebuildStrategyList()));
        host.Strategies.FailReadOf = null;

        JobRun run = (await host.SendAsync(new RebuildStrategyList())).Value;

        run.ShouldBe(new JobRun(10, true));
        (await ListedAsync(host)).Select(r => r.StrategyId!.Value).ShouldBe(strategies, ignoreOrder: true);
    }

    [Fact]
    public async Task GivenAListWriteThatFails_WhenTheRebuildRuns_ThenItStopsAndTheNextRunReadsThePageAgain()
    {
        // Arrange: the kind of failure that would be the strategy's own if reading it had thrown it.
        FailingList list = new();
        using TestHost host = new(builder => builder.RegisterInstance(list).As<IStrategyListStore>());
        list.Inner = host.StrategyList;
        List<QxId> strategies = await SeedAsync(host, 2);
        list.FailWriteOf = strategies.OrderBy(id => id.ToString(), StringComparer.Ordinal).Last();

        // Act
        await Should.ThrowAsync<InvalidOperationException>(() => host.SendAsync(new RebuildStrategyList()));
        Versioned<string?>? saved = await host.Checkpoints.GetAsync(RebuildStrategyListHandler.Job, Ct);
        list.FailWriteOf = null;
        JobRun run = (await host.SendAsync(new RebuildStrategyList())).Value;

        // Assert
        saved.ShouldBeNull();
        run.ShouldBe(new JobRun(2, true));
        (await ListedAsync(host)).Select(r => r.StrategyId!.Value).ShouldBe(strategies, ignoreOrder: true);
    }

    [Fact]
    public async Task GivenARunThatIsCancelledPartWay_WhenTheRebuildIsStartedAgain_ThenTheFinishedPageIsNotReadAgain()
    {
        using TestHost host = new();
        List<QxId> strategies = await SeedAsync(host, 60);
        QxId last = strategies.OrderBy(id => id.ToString(), StringComparer.Ordinal).Last();
        host.Strategies.FailReadOf = (last, new OperationCanceledException());
        await Should.ThrowAsync<OperationCanceledException>(() => host.SendAsync(new RebuildStrategyList()));
        host.Strategies.FailReadOf = null;

        JobRun run = (await host.SendAsync(new RebuildStrategyList())).Value;

        run.ShouldBe(new JobRun(10, true));
    }

    [Fact]
    public async Task GivenAnotherRunThatSavedFirst_WhenTheRebuildSavesItsPage_ThenItStopsAndAnswersNotFinished()
    {
        // Arrange: the other run saves while this one is on its first page.
        FailingList list = new();
        using TestHost host = new(builder => builder.RegisterInstance(list).As<IStrategyListStore>());
        list.Inner = host.StrategyList;
        await SeedAsync(host, 60);
        list.OnFirstWrite = () => host.Checkpoints.SaveAsync(RebuildStrategyListHandler.Job, "the other run's position", null, Ct);

        // Act
        JobRun run = (await host.SendAsync(new RebuildStrategyList())).Value;

        // Assert
        run.ShouldBe(new JobRun(50, false));
        (await host.Checkpoints.GetAsync(RebuildStrategyListHandler.Job, Ct))!.Value.ShouldBe("the other run's position");
        host.Strategies.IdPageReads.ShouldBe(1);
    }

    private static async Task<List<QxId>> SeedAsync(TestHost host, int count)
    {
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        List<QxId> strategies = [];
        for (int i = 0; i < count; i++)
        {
            strategies.Add((await host.SeedStrategyAsync(agent, owner)).Id);
        }

        return strategies;
    }

    private static async Task<IReadOnlyList<StrategyListRow>> ListedAsync(TestHost host) => (await host.StrategyList.ListAsync(1_000, null, Ct)).Items;

    private sealed class FailingList : IStrategyListStore
    {
        public InMemoryStrategyListStore Inner { get; set; } = null!;

        public QxId? FailWriteOf { get; set; }

        public Func<Task>? OnFirstWrite { get; set; }

        public async Task<WriteOutcome> TryAddAsync(QxId strategyId, QxId agentId, CancellationToken cancellationToken)
        {
            if (OnFirstWrite is { } first)
            {
                OnFirstWrite = null;
                await first();
            }

            return strategyId == FailWriteOf
                ? throw new InvalidOperationException("The table service returned no ETag.")
                : await Inner.TryAddAsync(strategyId, agentId, cancellationToken);
        }

        public Task<Page<StrategyListRow>> ListAsync(int limit, string? continuationToken, CancellationToken cancellationToken) =>
            Inner.ListAsync(limit, continuationToken, cancellationToken);

        public Task<Page<StrategyListRow>> ListByAgentAsync(QxId agentId, int limit, string? continuationToken, CancellationToken cancellationToken) =>
            Inner.ListByAgentAsync(agentId, limit, continuationToken, cancellationToken);
    }
}
