// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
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
    public async Task GivenAConfirmedRollout_WhenTheJobRuns_ThenEachRebuildPassesAtOnceAndFinishesOnceTheOldJobsAreGone()
    {
        // Arrange
        using WorkerHost host = new(job: true);
        await ConfirmAsync(host);

        // Act
        await RunAsync(host);
        string?[] first = await StatesAsync(host);
        host.Time.Advance(CatchUpJob.Settling - TimeSpan.FromSeconds(1));
        await RunAsync(host);
        string?[] early = await StatesAsync(host);
        host.Time.Advance(TimeSpan.FromSeconds(1));
        await RunAsync(host);
        int done = Count(host, Done);
        host.Time.Advance(TimeSpan.FromHours(1));
        await ConfirmAsync(host);
        await RunAsync(host);

        // Assert
        first.ShouldAllBe(s => s!.StartsWith("1 Waiting "));
        early.ShouldBe(first);
        (done, Count(host, Done)).ShouldBe((CatchUpJob.Rebuilds.Count, CatchUpJob.Rebuilds.Count));
    }

    [Fact]
    public async Task GivenARolloutNobodyConfirmed_WhenTheJobRunsForDays_ThenNothingStartsAndItSaysSo()
    {
        // Arrange
        using WorkerHost host = new(job: true);

        // Act
        await RunAsync(host);
        host.Time.Advance(TimeSpan.FromDays(2));
        int code = await RunAsync(host);

        // Assert
        code.ShouldBe(JobRunner.Succeeded);
        (await StatesAsync(host)).ShouldAllBe(s => s == null);
        Count(host, 4031).ShouldBe(2 * CatchUpJob.Rebuilds.Count);
    }

    [Theory]
    [InlineData("0 Done 2026-01-01T00:00:00.0000000+00:00", true)]
    [InlineData("not a state", true)]
    [InlineData("2 Done 2026-01-01T00:00:00.0000000+00:00", false)]
    [InlineData("2 Second 2026-01-01T00:00:00.0000000+00:00", false)]
    public async Task GivenAStateOfAnotherRevision_WhenTheRolloutIsConfirmed_ThenOnlyAnEarlierOrUnreadableOneIsDueAgain(string state, bool due)
    {
        // Arrange
        using WorkerHost host = new(job: true);
        await SetAsync(host, CatchUpJob.StateRow(WorkerJobs.SearchIndexRebuild), state);

        // Act
        await ConfirmAsync(host);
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
        await ConfirmAsync(host);
        await SetAsync(host, CatchUpJob.StateRow(WorkerJobs.EnforcementListRebuild), $"1 Second {host.Time.GetUtcNow():O}");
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

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task GivenARebuildThatUsesUpEveryRunAndFails_WhenTheJobRunsAgain_ThenTheOthersGetTheirTurn(int read)
    {
        // Arrange: reading the first rebuild's position takes longer than a whole run, and then fails: when its pass is
        // prepared, or in its first step.
        int reads = 0;
        Action? step = null;
        using WorkerHost host = new(job: true, configure: b => b.RegisterDecorator<IJobCheckpointStore>((_, _, inner) => new SlowCheckpoints(inner, () => step?.Invoke())));
        await ConfirmAsync(host);
        host.Time.Advance(CatchUpJob.Settling);
        step = () =>
        {
            if (++reads < read)
            {
                return;
            }

            host.Time.Advance(CatchUpJob.Budget);
            throw new InvalidOperationException("The storage is slow.");
        };

        // Act
        await RunAsync(host);
        int first = Count(host, Done);
        await RunAsync(host);

        // Assert
        (first, Count(host, Done)).ShouldBe((0, CatchUpJob.Rebuilds.Count - 1));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAStepUnderWayThatReadNoPosition_WhenAPassStarts_ThenThatStepCanNoLongerSaveItsPlace(bool everSaved)
    {
        // Arrange: a step an operator started has read that there is no position, and saves its own when the pass is about to start.
        Action? step = null;
        using WorkerHost host = new(job: true, configure: b => b.RegisterDecorator<IJobCheckpointStore>((_, _, inner) => new SlowCheckpoints(inner, () => step?.Invoke())));
        if (everSaved)
        {
            await SetAsync(host, RebuildEnforcementListHandler.Job, null);
        }

        IJobCheckpointStore checkpoints = host.Resolve<IJobCheckpointStore>();
        VersionToken? read = (await checkpoints.GetAsync(RebuildEnforcementListHandler.Job, Ct))?.Version;
        await ConfirmAsync(host);
        List<ConditionalWriteStatus> late = [];
        int reads = 0;
        step = () =>
        {
            // The first read prepares the pass; the second is its first step.
            if (++reads < 2)
            {
                return;
            }

            step = null;
            late.Add(checkpoints.SaveAsync(RebuildEnforcementListHandler.Job, "behind the pass", read, Ct).GetAwaiter().GetResult().Status);
        };

        // Act
        await RunAsync(host);

        // Assert
        late.ShouldHaveSingleItem().ShouldNotBe(ConditionalWriteStatus.Updated);
        (await StatesAsync(host)).ShouldAllBe(s => s!.StartsWith("1 Waiting "));
    }

    [Fact]
    public async Task GivenAPassAnOperatorLeftUnfinished_WhenItsCatchUpStarts_ThenItStartsFromTheBeginning()
    {
        // Arrange: gone on from there, this position would fail.
        using WorkerHost host = new(job: true);
        await SetAsync(host, RebuildEnforcementListHandler.Job, "no such place");
        await ConfirmAsync(host);

        // Act
        int code = await RunAsync(host);

        // Assert
        code.ShouldBe(JobRunner.Succeeded);
        (await StatesAsync(host)).ShouldAllBe(s => s!.StartsWith("1 Waiting "));
    }

    [Fact]
    public async Task GivenMoreThanOneStepOfActions_WhenTheirCatchUpRuns_ThenTheFirstRunListsThemAll()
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

        await ConfirmAsync(host);

        // Act
        await RunAsync(host);

        // Assert
        (await StatesAsync(host)).ShouldAllBe(s => s!.StartsWith("1 Waiting "));
        host.Logs.Entries.ShouldContain(e => e.EventId == 4020 && e.Message.Contains($"processed {Actions}"));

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

    // Runs `step` each time the first rebuild's position is read.
    private sealed class SlowCheckpoints(IJobCheckpointStore inner, Action step) : IJobCheckpointStore
    {
        public Task<Versioned<string?>?> GetAsync(string job, CancellationToken cancellationToken)
        {
            if (job == RebuildEnforcementListHandler.Job)
            {
                step();
            }

            return inner.GetAsync(job, cancellationToken);
        }

        public Task<ConditionalWriteResult> SaveAsync(string job, string? position, VersionToken? expected, CancellationToken cancellationToken) =>
            inner.SaveAsync(job, position, expected, cancellationToken);

        public Task<VersionToken> RecordObligationAsync(string job, JobObligation obligation, CancellationToken cancellationToken) =>
            inner.RecordObligationAsync(job, obligation, cancellationToken);

        public Task<Page<Versioned<JobObligation>>> ListObligationsAsync(string job, int limit, string? continuationToken, CancellationToken cancellationToken) =>
            inner.ListObligationsAsync(job, limit, continuationToken, cancellationToken);

        public Task<bool> SettleObligationAsync(string job, string key, VersionToken expected, CancellationToken cancellationToken) =>
            inner.SettleObligationAsync(job, key, expected, cancellationToken);
    }

    private static Task<int> RunAsync(WorkerHost host) => host.Resolve<JobRunner>().RunAsync(WorkerJobs.CatchUp, [], Ct);

    private static async Task ConfirmAsync(WorkerHost host) =>
        (await host.Resolve<JobRunner>().RunAsync(WorkerJobs.CatchUp, [WorkerJobs.CatchUpConfirm], Ct)).ShouldBe(JobRunner.Succeeded);

    private static async Task<string?[]> StatesAsync(WorkerHost host)
    {
        List<string?> states = [];
        foreach (CatchUpJob.Rebuild rebuild in CatchUpJob.Rebuilds)
        {
            states.Add((await host.Resolve<IJobCheckpointStore>().GetAsync(CatchUpJob.StateRow(rebuild.Job), Ct))?.Value);
        }

        return [.. states];
    }

    private static int Count(WorkerHost host, int eventId) => host.Logs.Entries.Count(e => e.EventId == eventId);

    private static async Task SetAsync(WorkerHost host, string row, string? value)
    {
        IJobCheckpointStore checkpoints = host.Resolve<IJobCheckpointStore>();
        (await checkpoints.SaveAsync(row, value, (await checkpoints.GetAsync(row, Ct))?.Version, Ct)).Status.ShouldBe(ConditionalWriteStatus.Updated);
    }
}
