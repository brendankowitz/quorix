// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Configuration;
using Quorix.Application.Features.Jobs;
using Quorix.DataLayer.InMemory.Queues;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;
using Quorix.Workers.Jobs;

namespace Quorix.Workers.Tests.Jobs;

public sealed class JobRunnerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("no-such-job", null)]
    [InlineData(WorkerJobs.VisibilityOutbox, "ag_01J9Z3K4M5N6P")]
    [InlineData(WorkerJobs.VisibilityRecompute, null)]
    [InlineData(WorkerJobs.VisibilityRecompute, "th_01J9Z3K4M5N6P")]
    [InlineData(WorkerJobs.VisibilityRecompute, "not a reference")]
    [InlineData(WorkerJobs.AggregatesRebuild, "now")]
    [InlineData(WorkerJobs.AgentListRebuild, "now")]
    [InlineData(WorkerJobs.Leaderboards, "now")]
    [InlineData(WorkerJobs.StrategyListRebuild, "now")]
    [InlineData(WorkerJobs.EnforcementListRebuild, "now")]
    [InlineData(WorkerJobs.ReportCasesRebuild, "now")]
    [InlineData(WorkerJobs.SearchIndexRebuild, "now")]
    [InlineData(WorkerJobs.PublishingPause, "true")]
    [InlineData(WorkerJobs.CatchUp, "now")]
    [InlineData(WorkerJobs.VerifyClaims, "now")]
    public async Task GivenAnUnknownJobOrArgument_WhenRun_ThenItExitsWithTheUsageCodeAndDoesNothing(string name, string? argument)
    {
        // Arrange
        using WorkerHost host = new(job: true);

        // Act
        int code = await host.Resolve<JobRunner>().RunAsync(name, argument is null ? [] : [argument], Ct);

        // Assert
        code.ShouldBe(JobRunner.Usage);
        (await host.Resolve<InMemoryVisibilityQueue>().ReceiveAsync(32, TimeSpan.Zero, Ct)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAnAgentReference_WhenTheRecomputeJobRuns_ThenItExitsCleanlyAndQueuesTheAgentsWalkUnderAMark()
    {
        // Arrange
        using WorkerHost host = new(job: true);
        NodeRef agent = NodeRef.Parse("ag_01J9Z3K4M5N6P");

        // Act
        int code = await host.Resolve<JobRunner>().RunAsync(WorkerJobs.VisibilityRecompute, [agent.ToString()], Ct);

        // Assert
        code.ShouldBe(JobRunner.Succeeded);
        PendingVisibility mark = (await host.Resolve<IVisibilityOutbox>().GetAsync(agent, null, Ct)).ShouldNotBeNull();
        mark.Confirmed.ShouldBeTrue();
        (await host.Resolve<InMemoryVisibilityQueue>().ReceiveAsync(32, TimeSpan.Zero, Ct)).ShouldHaveSingleItem().Body
            .ShouldBe(new VisibilityWork(mark.Mark, true, null));
    }

    [Theory]
    [InlineData(WorkerJobs.VisibilityOutbox)]
    [InlineData(WorkerJobs.CatchUp)]
    [InlineData(WorkerJobs.ResolveClaims)]
    [InlineData(WorkerJobs.VerifyClaims)]
    [InlineData(WorkerJobs.UnclaimedAgents)]
    [InlineData(WorkerJobs.VisibilityRebuild)]
    [InlineData(WorkerJobs.QuarantinePointerRebuild)]
    [InlineData(WorkerJobs.AgentListRebuild)]
    [InlineData(WorkerJobs.Leaderboards)]
    [InlineData(WorkerJobs.StrategyListRebuild)]
    [InlineData(WorkerJobs.EnforcementListRebuild)]
    [InlineData(WorkerJobs.ReportCasesRebuild)]
    [InlineData(WorkerJobs.SearchIndexRebuild)]
    public async Task GivenEmptyStorage_WhenAScheduledOrRebuildJobRunsWithoutAnIdInstance_ThenItSucceeds(string name)
    {
        // Arrange: jobs hold no ID instance, so one that tried to mint an ID would fail.
        using WorkerHost host = new(job: true);

        // Act
        int code = await host.Resolve<JobRunner>().RunAsync(name, [], Ct);

        // Assert
        code.ShouldBe(JobRunner.Succeeded);
        host.Logs.Entries.ShouldContain(e => e.EventId == 4020);
    }

    [Fact]
    public async Task GivenPublishingNotPaused_WhenTheAggregatesRebuildRuns_ThenItIsRefusedUntilPublishingIsPausedAndThenSucceeds()
    {
        // Arrange
        using WorkerHost host = new(job: true);
        JobRunner runner = host.Resolve<JobRunner>();

        // Act
        int refused = await runner.RunAsync(WorkerJobs.AggregatesRebuild, [], Ct);
        int paused = await runner.RunAsync(WorkerJobs.PublishingPause, [], Ct);
        bool whilePaused = await host.Resolve<IMaintenanceStore>().IsPublishingPausedAsync(Ct);
        int rebuilt = await runner.RunAsync(WorkerJobs.AggregatesRebuild, [], Ct);
        int resumed = await runner.RunAsync(WorkerJobs.PublishingResume, [], Ct);

        // Assert
        refused.ShouldBe(JobRunner.Failed);
        host.Logs.Entries.ShouldContain(e => e.EventId == 4021, "the refusal is logged with its code");
        (paused, rebuilt, resumed).ShouldBe((JobRunner.Succeeded, JobRunner.Succeeded, JobRunner.Succeeded));
        whilePaused.ShouldBeTrue();
        (await host.Resolve<IMaintenanceStore>().IsPublishingPausedAsync(Ct)).ShouldBeFalse();
    }

    [Fact]
    public async Task GivenTheWorkersCatalog_WhenTheLeaderboardsJobRuns_ThenItReadsItsLiquidInstrumentsWithinTheBoundsAndSavesABoard()
    {
        using WorkerHost host = new(job: true);

        int code = await host.Resolve<JobRunner>().RunAsync(WorkerJobs.Leaderboards, [], Ct);

        code.ShouldBe(JobRunner.Succeeded);
        (await host.Resolve<ILeaderboardStore>().GetPeerAsync(Ct)).ShouldNotBeNull().ComputedAt.ShouldBe(host.Time.GetUtcNow());
        host.Resolve<MarketCatalog>().Instruments.Count(i => i.AboveLiquidityFloor).ShouldBeInRange(1, LeaderboardLimits.Default.MaxInstruments);
    }

    [Fact]
    public void GivenTheRestartArgument_WhenTheSearchIndexRebuildIsParsed_ThenItStartsFromTheBeginning()
    {
        WorkerJobs.Parse(WorkerJobs.SearchIndexRebuild, ["restart"], out string? usage).ShouldBe(new RebuildSearchIndex(FromStart: true));
        usage.ShouldBeNull();
        WorkerJobs.Parse(WorkerJobs.SearchIndexRebuild, [], out _).ShouldBe(new RebuildSearchIndex());
    }

    [Fact]
    public void GivenAJobHost_WhenAnIdIsMinted_ThenItIsRefused() =>
        Should.Throw<InvalidOperationException>(() =>
        {
            using WorkerHost host = new(job: true);
            host.Resolve<IQxIdGenerator>().NewId();
        });
}
