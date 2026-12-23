// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Features.Jobs;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Workers.Jobs;

namespace Quorix.Workers.Tests.Jobs;

public sealed class CatchUpJobTests
{
    private const int Done = 4024;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenANewDeployment_WhenTheJobRunsEveryHour_ThenEachRebuildRunsOnceAfterTheOldWorkersAreGone()
    {
        // Arrange
        using WorkerHost host = new(job: true);

        // Act
        int first = await RunAsync(host);
        host.Time.Advance(CatchUpJob.Settling - TimeSpan.FromSeconds(1));
        int early = await RunAsync(host);
        int before = Count(host, Done);
        host.Time.Advance(TimeSpan.FromSeconds(1));
        int due = await RunAsync(host);
        int after = Count(host, Done);
        host.Time.Advance(TimeSpan.FromHours(1));
        int later = await RunAsync(host);

        // Assert
        (first, early, due, later).ShouldBe((JobRunner.Succeeded, JobRunner.Succeeded, JobRunner.Succeeded, JobRunner.Succeeded));
        (before, after, Count(host, Done)).ShouldBe((0, CatchUpJob.Rebuilds.Count, CatchUpJob.Rebuilds.Count));
    }

    [Theory]
    [InlineData("0 Done 2026-01-01T00:00:00.0000000+00:00", true)]
    [InlineData("not a state", true)]
    [InlineData("2 Done 2026-01-01T00:00:00.0000000+00:00", false)]
    [InlineData("2 Begun 2026-01-01T00:00:00.0000000+00:00", false)]
    public async Task GivenAStateOfAnotherRevision_WhenTheJobRuns_ThenOnlyAnEarlierOrUnreadableOneIsDueAgain(string state, bool due)
    {
        // Arrange
        using WorkerHost host = new(job: true);
        await SetAsync(host, CatchUpJob.StateRow(WorkerJobs.SearchIndexRebuild), state);

        // Act
        await RunAsync(host);
        host.Time.Advance(CatchUpJob.Settling);
        await RunAsync(host);

        // Assert
        Count(host, Done).ShouldBe(CatchUpJob.Rebuilds.Count - (due ? 0 : 1));
    }

    [Fact]
    public async Task GivenARebuildThatFails_WhenTheJobRuns_ThenTheOthersFinishAndTheNextRunTriesItAgain()
    {
        // Arrange: a position its store never returned makes the list of actions refuse to go on.
        using WorkerHost host = new(job: true);
        await RunAsync(host);
        await SetAsync(host, CatchUpJob.StateRow(WorkerJobs.EnforcementListRebuild), $"1 Begun {host.Time.GetUtcNow():O}");
        await SetAsync(host, RebuildEnforcementListHandler.Job, "no such place");
        host.Time.Advance(CatchUpJob.Settling);

        // Act
        int failed = await RunAsync(host);
        int done = Count(host, Done);
        await SetAsync(host, RebuildEnforcementListHandler.Job, null);
        int repaired = await RunAsync(host);

        // Assert
        (failed, repaired).ShouldBe((JobRunner.Failed, JobRunner.Succeeded));
        (done, Count(host, Done), Count(host, 4025)).ShouldBe((CatchUpJob.Rebuilds.Count - 1, CatchUpJob.Rebuilds.Count, 1));
    }

    [Fact]
    public async Task GivenAPassAnOperatorLeftUnfinished_WhenItsCatchUpStarts_ThenItStartsFromTheBeginning()
    {
        // Arrange: gone on from there, this position would fail.
        using WorkerHost host = new(job: true);
        await SetAsync(host, RebuildEnforcementListHandler.Job, "no such place");
        await RunAsync(host);
        host.Time.Advance(CatchUpJob.Settling);

        // Act
        int code = await RunAsync(host);

        // Assert
        code.ShouldBe(JobRunner.Succeeded);
        Count(host, Done).ShouldBe(CatchUpJob.Rebuilds.Count);
    }

    [Fact]
    public async Task GivenMoreThanOneStepOfActions_WhenTheirCatchUpRuns_ThenOneRunListsThemAll()
    {
        // Arrange
        using WorkerHost host = new(job: true);
        IEnforcementStore actions = host.Resolve<IEnforcementStore>();
        const int Actions = RebuildEnforcementListHandler.MaxPerRun + 1;
        for (int i = 0; i < Actions; i++)
        {
            NodeRef agent = new(NodeType.Agent, Id(i));
            await actions.AppendAsync(new EnforcementAction(Id(Actions + i), agent, SanctionStep.Notice, "spam", [], DecisionMaker.Automated, [], host.Time.GetUtcNow(), null, AppealState.None, null), Ct);
        }

        await RunAsync(host);
        host.Time.Advance(CatchUpJob.Settling);

        // Act
        await RunAsync(host);

        // Assert
        host.Logs.Entries.ShouldContain(e => e.EventId == Done && e.Message.Contains(WorkerJobs.EnforcementListRebuild) && e.Message.Contains($"processed {Actions}"));

        static QxId Id(int number) => QxId.Parse($"01J9Z3K4M{number:D4}", System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public void GivenTheRebuilds_WhenListed_ThenEachIsOnceAJobWithoutArgumentsAndNoneNeedsPublishingPaused()
    {
        CatchUpJob.Rebuilds.Select(r => r.Job).ShouldBeUnique();
        foreach (CatchUpJob.Rebuild rebuild in CatchUpJob.Rebuilds)
        {
            WorkerJobs.Parse(rebuild.Job, [], out _).ShouldNotBeNull();
            rebuild.Revision.ShouldBeGreaterThan(0);
        }

        CatchUpJob.Rebuilds.ShouldNotContain(r => r.Job == WorkerJobs.AggregatesRebuild);
    }

    private static Task<int> RunAsync(WorkerHost host) => host.Resolve<JobRunner>().RunAsync(WorkerJobs.CatchUp, [], Ct);

    private static int Count(WorkerHost host, int eventId) => host.Logs.Entries.Count(e => e.EventId == eventId);

    private static async Task SetAsync(WorkerHost host, string row, string? value)
    {
        IJobCheckpointStore checkpoints = host.Resolve<IJobCheckpointStore>();
        (await checkpoints.SaveAsync(row, value, (await checkpoints.GetAsync(row, Ct))?.Version, Ct)).Status.ShouldBe(ConditionalWriteStatus.Updated);
    }
}
