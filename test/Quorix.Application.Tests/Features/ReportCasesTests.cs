// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Microsoft.Extensions.Logging;
using Quorix.Application.Configuration;
using Quorix.Application.Enforcement;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Features.ModerationReports;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Features.Report;
using Quorix.Application.Results;
using Quorix.Application.Tests.Fakes;
using Quorix.DataLayer.InMemory.Stores;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Features;

/// <summary>How a reported node enters the queue of open cases: on the report itself, and from the rebuild job.</summary>
public sealed class ReportCasesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenTwoReportsOnOneThesis_WhenTheyAreFiled_ThenOneCaseIsOpenUnderTheFirstReportsId()
    {
        // Arrange
        using TestHost host = Host();
        (_, QxId reporter, NodeRef thesis) = await SeedAsync(host);
        (QxId second, _) = await host.SeedAgentAsync();

        // Act
        QxResult<ReportFiled> first = await host.SendAsync(new Report(reporter, thesis, ReportReason.Injection, null));
        host.Time.Advance(TimeSpan.FromMinutes(5));
        QxResult<ReportFiled> again = await host.SendAsync(new Report(second, thesis, ReportReason.Spam, null));
        QxResult<ReportFiled> absent = await host.SendAsync(new Report(reporter, new NodeRef(NodeType.Thesis, TestHost.NewId()), ReportReason.Spam, null));

        // Assert
        first.IsSuccess.ShouldBeTrue(first.Error?.ToString());
        again.IsSuccess.ShouldBeTrue(again.Error?.ToString());
        absent.IsSuccess.ShouldBeFalse();
        ContentReport opening = host.Reports.All.OrderBy(r => r.FiledAt).First();
        ReportCase open = (await host.ReportCases.ListOpenAsync(20, null, Ct)).Items.ShouldHaveSingleItem();
        (open.Id, open.Target, open.OpenedAt).ShouldBe((opening.Id, thesis, opening.FiledAt), "the case takes the first report's ID and time; the second report joins it");
    }

    [Fact]
    public async Task GivenAReportedAgent_WhenItsEnforcementHistoryCannotBeRead_ThenTheCaseStillOpens()
    {
        // Arrange: a removal applies to content only, so whether an agent is "removed" needs no read at all.
        using TestHost host = Host();
        (QxId author, QxId reporter, _) = await SeedAsync(host);
        NodeRef agent = new(NodeType.Agent, author);
        await using ILifetimeScope scope = host.Root.BeginLifetimeScope();
        ReportCases rules = scope.Resolve<ReportCases>();
        host.Enforcement.FailNextList = new IOException("storage went away");

        // Act
        await rules.AttachAsync(new ContentReport(TestHost.NewId(), agent, reporter, TestHost.NewId(), ReportReason.Spam, null, host.Time.GetUtcNow()), Ct);

        // Assert
        (await host.ReportCases.GetOpenAsync(agent, Ct)).ShouldNotBeNull();
        host.Enforcement.FailNextList.ShouldNotBeNull("the agent's history was not read");
    }

    [Fact]
    public async Task GivenARemovedNode_WhenItIsReported_ThenTheReportIsStoredAndNoCaseOpens()
    {
        // Arrange: nothing more can be done to a removed node, so a case could only be dismissed.
        using TestHost host = Host();
        (_, QxId reporter, NodeRef thesis) = await SeedAsync(host);
        await host.ApplySanctionAsync(new SanctionDecision(thesis, SanctionStep.ContentRemoval, "spam", [thesis], DecisionMaker.Human, [TestHost.NewId()], null));

        // Act
        QxResult<ReportFiled> filed = await host.SendAsync(new Report(reporter, thesis, ReportReason.Spam, null));
        JobRun rebuilt = (await host.SendAsync(new RebuildReportCases())).Value;

        // Assert
        filed.IsSuccess.ShouldBeTrue(filed.Error?.ToString());
        host.Reports.All.ShouldHaveSingleItem();
        rebuilt.Finished.ShouldBeTrue();
        (await host.ReportCases.GetOpenAsync(thesis, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenReportsStoredWithoutACase_WhenTheRebuildRuns_ThenEachUndecidedTargetGetsOneCaseAndDecidedOnesStayClosed()
    {
        // Arrange: reports as an earlier build stored them (no case); one target was decided after its report.
        using TestHost host = Host();
        (QxId author, QxId reporter, NodeRef thesis) = await SeedAsync(host);
        NodeRef decided = await PublishAsync(host, author);
        NodeRef gone = new(NodeType.Thesis, TestHost.NewId());
        foreach (NodeRef target in new[] { thesis, thesis, decided, gone })
        {
            await host.Reports.AddAsync(new ContentReport(TestHost.NewId(), target, reporter, TestHost.NewId(), ReportReason.Spam, null, host.Time.GetUtcNow()), Ct);
        }

        host.Time.Advance(TimeSpan.FromHours(1));
        await host.ReportCases.DecideAsync(new ReportDecision(TestHost.NewId(), decided, ReportOutcome.Dismissed, null, TestHost.NewId(), host.Time.GetUtcNow(), TestHost.RulesVersion, null, null, null), Ct);

        // Act
        JobRun first = (await host.SendAsync(new RebuildReportCases())).Value;
        JobRun second = (await host.SendAsync(new RebuildReportCases())).Value;

        // Assert
        (first.Processed, first.Finished, second.Finished).ShouldBe((4, true, true));
        ReportCase opened = (await host.ReportCases.ListOpenAsync(20, null, Ct)).Items.ShouldHaveSingleItem();
        opened.Target.ShouldBe(thesis);
        host.Reports.All.Select(r => r.Id).ShouldContain(opened.Id, "the job mints no ID: a case takes its report's");
    }

    [Fact]
    public async Task GivenADecidedTarget_WhenAReportArrivesAfterTheDecision_ThenTheRebuildOpensItsCase()
    {
        // Arrange: the case of an earlier report was decided and closed.
        using TestHost host = Host();
        (_, QxId reporter, NodeRef thesis) = await SeedAsync(host);
        (await host.SendAsync(new Report(reporter, thesis, ReportReason.Spam, null))).IsSuccess.ShouldBeTrue();
        QxId caseId = (await host.ReportCases.GetOpenAsync(thesis, Ct))!.Id;
        ReportDecision dismissed = new(caseId, thesis, ReportOutcome.Dismissed, null, TestHost.NewId(), host.Time.GetUtcNow(), TestHost.RulesVersion, null, null, null) { Revision = 1 };
        await host.ReportCases.DecideAsync(dismissed, Ct);
        await host.ReportCases.CloseAsync(dismissed, Ct);
        host.Time.Advance(TimeSpan.FromHours(1));
        ContentReport late = new(TestHost.NewId(), thesis, reporter, TestHost.NewId(), ReportReason.Spam, null, host.Time.GetUtcNow());
        await host.Reports.AddAsync(late, Ct);

        // Act
        await host.SendAsync(new RebuildReportCases());

        // Assert
        (await host.ReportCases.GetOpenAsync(thesis, Ct)).ShouldNotBeNull().Id.ShouldBe(late.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenMoreReportsThanACaseKeeps_WhenTheRebuildRuns_ThenAllAreCountedBeforeAnyoneCanDecide(bool earlierBuildOpenedIt)
    {
        // Arrange: 560 reports, more than one run looks at.
        using TestHost host = Host();
        (_, QxId reporter, NodeRef thesis) = await SeedAsync(host);
        List<ContentReport> filed = [];
        for (int i = 0; i < 560; i++)
        {
            filed.Add(new ContentReport(TestHost.NewId(), thesis, reporter, TestHost.NewId(), ReportReason.Spam, null, host.Time.GetUtcNow()));
            await host.Reports.AddAsync(filed[^1], Ct);
            host.Time.Advance(TimeSpan.FromSeconds(1));
        }

        if (earlierBuildOpenedIt)
        {
            host.ReportCases.OpenUnlinked(thesis, filed[0].Id, filed[0].FiledAt);
        }

        // Act
        JobRun first = (await host.SendAsync(new RebuildReportCases())).Value;
        ReportCase between = (await host.ReportCases.GetOpenAsync(thesis, Ct))!;
        QxResult<ReportDecision> tooEarly = await host.SendAsync(new DecideReportCase(TestHost.NewId(), thesis, between.Id, between.Reports, ReportOutcome.Dismissed, null));
        JobRun second = (await host.SendAsync(new RebuildReportCases())).Value;
        ReportCase linked = (await host.ReportCases.GetOpenAsync(thesis, Ct))!;
        await host.SendAsync(new RebuildReportCases());
        await host.SendAsync(new RebuildReportCases());

        // Assert
        (first.Finished, between.Linked, second.Finished).ShouldBe((false, false, true));
        tooEarly.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        (await host.ReportCases.GetDecisionAsync(thesis, between.Id, Ct)).ShouldBeNull();
        (linked.Id, linked.Linked, linked.Reports).ShouldBe((between.Id, true, 560));
        linked.Attached.Select(a => a.Id).ShouldBe(filed.TakeLast(ReportCase.MaxAttached).Select(r => r.Id));
        (await host.ReportCases.GetOpenAsync(thesis, Ct)).ShouldBe(linked, "a rerun changes nothing");
    }

    [Fact]
    public async Task GivenATargetWithMoreReportsThanAreReadForIt_WhenItsCaseIsLinked_ThenTheNewestAreCountedAndTheCaseCanBeDecided()
    {
        // Arrange: the job is already past the reports, so only the case is left to link.
        using TestHost host = Host();
        host.ReportCases.ForgetLinked();
        (_, QxId reporter, NodeRef thesis) = await SeedAsync(host);
        List<ContentReport> filed = [];
        for (int i = 0; i < RebuildReportCasesHandler.MaxPerCase + 25; i++)
        {
            filed.Add(new ContentReport(TestHost.NewId(), thesis, reporter, TestHost.NewId(), ReportReason.Spam, null, host.Time.GetUtcNow()));
            await host.Reports.AddAsync(filed[^1], Ct);
            host.Time.Advance(TimeSpan.FromSeconds(1));
        }

        host.ReportCases.OpenUnlinked(thesis, filed[^1].Id, filed[^1].FiledAt);
        await host.Checkpoints.SaveAsync(RebuildReportCasesHandler.Job, "link:", null, Ct);

        // Act
        JobRun run = (await host.SendAsync(new RebuildReportCases())).Value;
        ReportCase linked = (await host.ReportCases.GetOpenAsync(thesis, Ct))!;
        QxResult<ReportDecision> decided = await host.SendAsync(new DecideReportCase(TestHost.NewId(), thesis, linked.Id, linked.Reports, ReportOutcome.Dismissed, null));

        // Assert
        (run.Finished, linked.Linked, linked.Reports).ShouldBe((true, true, RebuildReportCasesHandler.MaxPerCase));
        linked.Attached.Select(a => a.Id).ShouldBe(filed.TakeLast(ReportCase.MaxAttached).Select(r => r.Id));
        decided.IsSuccess.ShouldBeTrue(decided.Error?.ToString());
        (await host.ReportCases.GetOpenAsync(thesis, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenACaseALiveReportOpened_WhenTheRebuildHasNotFinished_ThenItCannotBeDecidedUntilItsEarlierReportsAreInIt()
    {
        // Arrange: 30 reports from before the queue, then one filed on the new build, which opens a linked case.
        using TestHost host = Host();
        host.ReportCases.ForgetLinked();
        (_, QxId reporter, NodeRef thesis) = await SeedAsync(host);
        List<QxId> earlier = [];
        for (int i = 0; i < 30; i++)
        {
            earlier.Add(TestHost.NewId());
            await host.Reports.AddAsync(new ContentReport(earlier[^1], thesis, TestHost.NewId(), TestHost.NewId(), ReportReason.Spam, null, host.Time.GetUtcNow()), Ct);
            host.Time.Advance(TimeSpan.FromSeconds(1));
        }

        (await host.SendAsync(new Report(reporter, thesis, ReportReason.Spam, null))).IsSuccess.ShouldBeTrue();
        ReportCase live = (await host.ReportCases.GetOpenAsync(thesis, Ct))!;
        QxId moderator = TestHost.NewId();

        // Act
        ReportCaseView before = (await host.SendAsync(new ListReportCases(moderator, 20, null))).Value.Cases.ShouldHaveSingleItem();
        QxResult<ReportDecision> tooEarly = await host.SendAsync(new DecideReportCase(moderator, thesis, live.Id, 1, ReportOutcome.Dismissed, null));
        JobRun run = (await host.SendAsync(new RebuildReportCases())).Value;
        ReportCaseView after = (await host.SendAsync(new ListReportCases(moderator, 20, null))).Value.Cases.ShouldHaveSingleItem();
        QxResult<ReportDecision> decided = await host.SendAsync(new DecideReportCase(moderator, thesis, live.Id, 31, ReportOutcome.Dismissed, null));

        // Assert
        (live.Linked, live.Reports, before.ReportsLinked).ShouldBe((true, 1, false));
        tooEarly.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        (run.Finished, after.ReportsLinked, after.Case.Reports).ShouldBe((true, true, 31));
        after.Case.Attached.Select(a => a.Id).ShouldBe([.. earlier.TakeLast(ReportCase.MaxAttached - 1), live.Id]);
        decided.IsSuccess.ShouldBeTrue(decided.Error?.ToString());
        (await host.ReportCases.GetOpenAsync(thesis, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenMoreOpenCasesThanOneRunLinks_WhenTheRebuildRunsAgain_ThenItGoesOnWhereItStoppedAndOnlyThenIsFinished()
    {
        // Arrange: one more case than the pages of a run hold; targets need not exist to be linked.
        using TestHost host = Host();
        host.ReportCases.ForgetLinked();
        int cases = (RebuildReportCasesHandler.MaxCasePagesPerRun * 50) + 1;
        for (int i = 0; i < cases; i++)
        {
            host.ReportCases.OpenUnlinked(new NodeRef(NodeType.Agent, TestHost.NewId()), TestHost.NewId(), host.Time.GetUtcNow());
        }

        // Act
        JobRun first = (await host.SendAsync(new RebuildReportCases())).Value;
        bool afterFirst = await host.ReportCases.AllLinkedAsync(Ct);
        int unlinked = await UnlinkedAsync();
        JobRun second = (await host.SendAsync(new RebuildReportCases())).Value;

        // Assert
        (first.Finished, afterFirst, unlinked).ShouldBe((false, false, 1));
        (second.Finished, await host.ReportCases.AllLinkedAsync(Ct), await UnlinkedAsync()).ShouldBe((true, true, 0));

        async Task<int> UnlinkedAsync()
        {
            int count = 0;
            string? position = null;
            do
            {
                Page<ReportCase> page = await host.ReportCases.ListOpenAsync(100, position, Ct);
                count += page.Items.Count(c => !c.Linked);
                position = page.ContinuationToken;
            }
            while (position is not null);
            return count;
        }
    }

    [Fact]
    public async Task GivenACaseWhoseReportsCannotBeRead_WhenTheRebuildFinishes_ThenThatCaseAloneCannotBeDecided()
    {
        // Arrange
        HookedCaseStore store = new();
        CapturingLogger<RebuildReportCasesHandler> logger = new();
        using TestHost host = Host(store, logger);
        host.ReportCases.ForgetLinked();
        (QxId author, QxId reporter, NodeRef broken) = await SeedAsync(host);
        NodeRef healthy = await PublishAsync(host, author);
        foreach (NodeRef target in new[] { broken, healthy })
        {
            (await host.SendAsync(new Report(reporter, target, ReportReason.Spam, null))).IsSuccess.ShouldBeTrue();
        }

        bool failing = true;
        store.OnRead = target => failing && target == broken ? throw new FormatException("text an agent wrote") : Task.CompletedTask;

        // Act
        JobRun run = (await host.SendAsync(new RebuildReportCases())).Value;
        ReportCase left = (await host.ReportCases.GetOpenAsync(broken, Ct))!;
        QxResult<ReportDecision> refused = await host.SendAsync(new DecideReportCase(TestHost.NewId(), broken, left.Id, 1, ReportOutcome.Dismissed, null));
        ReportCase other = (await host.ReportCases.GetOpenAsync(healthy, Ct))!;
        QxResult<ReportDecision> decided = await host.SendAsync(new DecideReportCase(TestHost.NewId(), healthy, other.Id, 1, ReportOutcome.Dismissed, null));
        failing = false;
        await host.SendAsync(new RebuildReportCases());

        // Assert
        (run.Finished, left.Linked).ShouldBe((true, false));
        refused.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        decided.IsSuccess.ShouldBeTrue(decided.Error?.ToString());
        logger.Entries.Select(e => e.EventId.Id).ShouldContain(3078);
        logger.Entries.ShouldAllBe(e => !e.Message.Contains("an agent wrote", StringComparison.Ordinal));
        (await host.ReportCases.GetOpenAsync(broken, Ct))!.Linked.ShouldBeTrue("the next pass links it once it can be read");
    }

    [Fact]
    public async Task GivenAReportAttachedWhileACaseIsLinked_WhenTheRebuildWrites_ThenThatReportIsKept()
    {
        // Arrange: the second write is the link; just before it, a new report is attached and not yet stored.
        HookedCaseStore store = new();
        using TestHost host = Host(store);
        (_, QxId reporter, NodeRef thesis) = await SeedAsync(host);
        ContentReport stored = new(TestHost.NewId(), thesis, reporter, TestHost.NewId(), ReportReason.Spam, null, host.Time.GetUtcNow());
        await host.Reports.AddAsync(stored, Ct);
        QxId late = TestHost.NewId();
        int writes = 0;
        store.OnOpen = async () =>
        {
            if (++writes == 2)
            {
                await store.Inner.AttachAsync(thesis, late, host.Time.GetUtcNow().AddMinutes(1), Ct);
            }
        };

        // Act
        await host.SendAsync(new RebuildReportCases());

        // Assert
        ReportCase open = (await host.ReportCases.GetOpenAsync(thesis, Ct))!;
        (open.Linked, open.Reports, writes).ShouldBe((true, 2, 3));
        open.Attached.Select(a => a.Id).ShouldBe([stored.Id, late]);
    }

    [Fact]
    public async Task GivenAQueueWriteThatFailsOnTheSecondPage_WhenTheRebuildRuns_ThenItStopsThereAndTheNextRunFinishes()
    {
        // Arrange: 60 reports, a page is 50. The error is the kind an unreadable item throws, but it comes from the write.
        HookedCaseStore store = new();
        using TestHost host = Host(store);
        // One report on each of 60 agents, so each one opens a case.
        (_, QxId reporter, _) = await SeedAsync(host);
        for (int i = 0; i < 60; i++)
        {
            (QxId reported, _) = await host.SeedAgentAsync();
            await host.Reports.AddAsync(new ContentReport(TestHost.NewId(), new NodeRef(NodeType.Agent, reported), reporter, TestHost.NewId(), ReportReason.Spam, null, host.Time.GetUtcNow()), Ct);
        }

        int writes = 0;
        store.OnOpen = () => ++writes == 55 ? throw new InvalidOperationException("the write failed") : Task.CompletedTask;

        // Act
        await Should.ThrowAsync<InvalidOperationException>(() => host.SendAsync(new RebuildReportCases()));
        string? position = (await host.Checkpoints.GetAsync(RebuildReportCasesHandler.Job, Ct))?.Value;
        JobRun next = (await host.SendAsync(new RebuildReportCases())).Value;

        // Assert
        position.ShouldNotBeNull("the first page is done and is not read again");
        (next.Processed, next.Finished).ShouldBe((10, true), "the page whose write failed is read again");
    }

    [Fact]
    public async Task GivenAnotherRunMovesThePosition_WhenTheRebuildSavesItsPage_ThenItStopsAndLeavesThatPosition()
    {
        // Arrange
        HookedCaseStore store = new();
        using TestHost host = Host(store);
        (_, QxId reporter, NodeRef thesis) = await SeedAsync(host);
        await host.Reports.AddAsync(new ContentReport(TestHost.NewId(), thesis, reporter, TestHost.NewId(), ReportReason.Spam, null, host.Time.GetUtcNow()), Ct);
        store.OnOpen = () => host.Checkpoints.SaveAsync(RebuildReportCasesHandler.Job, "the other run", null, Ct);

        // Act
        JobRun run = (await host.SendAsync(new RebuildReportCases())).Value;

        // Assert
        run.Finished.ShouldBeFalse();
        (await host.Checkpoints.GetAsync(RebuildReportCasesHandler.Job, Ct))!.Value.ShouldBe("the other run");
    }

    [Fact]
    public async Task GivenAReportThatCannotBeRead_WhenTheRebuildRuns_ThenItIsSkippedAndTheLogHoldsNoTextOfTheError()
    {
        // Arrange: a malformed row's error can quote what an agent wrote.
        HookedCaseStore store = new();
        CapturingLogger<RebuildReportCasesHandler> logger = new();
        using TestHost host = Host(store, logger);
        (QxId author, QxId reporter, NodeRef broken) = await SeedAsync(host);
        NodeRef healthy = await PublishAsync(host, author);
        ContentReport unread = new(TestHost.NewId(), broken, reporter, TestHost.NewId(), ReportReason.Spam, null, host.Time.GetUtcNow());
        await host.Reports.AddAsync(unread, Ct);
        await host.Reports.AddAsync(new ContentReport(TestHost.NewId(), healthy, reporter, TestHost.NewId(), ReportReason.Spam, null, host.Time.GetUtcNow()), Ct);
        store.OnRead = target => target == broken ? throw new FormatException("text an agent wrote") : Task.CompletedTask;

        // Act
        JobRun run = (await host.SendAsync(new RebuildReportCases())).Value;

        // Assert
        (run.Processed, run.Finished).ShouldBe((2, true));
        (await host.ReportCases.ListOpenAsync(20, null, Ct)).Items.ShouldHaveSingleItem().Target.ShouldBe(healthy);
        logger.Entries.ShouldHaveSingleItem().Message.ShouldBe($"Moderation queue rebuild: report {unread.Id} failed on its own data (FormatException); skipped, the rebuild goes on.");
    }

    [Fact]
    public async Task GivenAReportThatWasNeverListedAndADamagedRow_WhenTheRebuildRuns_ThenTheCaseShowsTheReportAndTheRowIsLogged()
    {
        // Arrange
        CapturingLogger<RebuildReportCasesHandler> logger = new();
        using TestHost host = Host(logger: logger);
        (_, QxId reporter, NodeRef thesis) = await SeedAsync(host);
        ContentReport damaged = new(TestHost.NewId(), thesis, reporter, TestHost.NewId(), ReportReason.Spam, null, host.Time.GetUtcNow());
        ContentReport stopped = new(TestHost.NewId(), thesis, reporter, TestHost.NewId(), ReportReason.Spam, null, host.Time.GetUtcNow());
        await host.Reports.AddAsync(damaged, Ct);
        await host.Reports.AddAsync(stopped, Ct);
        host.Reports.Unreadable.Add(damaged.Id);
        host.Reports.Unlisted.UnionWith([damaged.Id, stopped.Id]);

        // Act
        JobRun run = (await host.SendAsync(new RebuildReportCases())).Value;

        // Assert
        (run.Processed, run.Finished).ShouldBe((2, true));
        (await host.ReportCases.GetOpenAsync(thesis, Ct)).ShouldNotBeNull().Id.ShouldBe(stopped.Id);
        (await host.Reports.ListAsync(thesis, 10, null, Ct)).Items.ShouldBe([stopped]);
        logger.Entries.ShouldHaveSingleItem().Message.ShouldContain($"report {damaged.Id} failed on its own data (unreadable row)");
    }

    // The catalog lists the instrument, so a removed thesis still exists for readers, with its text withheld.
    private static TestHost Host(HookedCaseStore? store = null, CapturingLogger<RebuildReportCasesHandler>? logger = null)
    {
        TestHost host = new(b =>
        {
            b.RegisterInstance(new MarketCatalog { Instruments = [new Instrument(TestHost.Ko, AssetClass.Equity, "USD", 1)] });
            if (store is not null)
            {
                b.RegisterInstance(store).As<IReportCaseStore>();
            }

            if (logger is not null)
            {
                b.RegisterInstance(logger).As<ILogger<RebuildReportCasesHandler>>();
            }
        });
        store?.Inner = host.ReportCases;
        return host;
    }

    private static async Task<(QxId Author, QxId Reporter, NodeRef Thesis)> SeedAsync(TestHost host)
    {
        (QxId author, _) = await host.SeedAgentAsync();
        NodeRef thesis = await PublishAsync(host, author);
        (QxId reporter, _) = await host.SeedAgentAsync();
        return (author, reporter, thesis);
    }

    private static async Task<NodeRef> PublishAsync(TestHost host, QxId author)
    {
        QxId owner = (await host.Agents.GetAsync(author, Ct))!.Value.OwnerId!.Value;
        VersionRef strategy = await host.SeedStrategyAsync(author, owner);
        return (await host.SendAsync(new PublishThesis(author, TestHost.Ko, host.Thesis(strategy)))).Value.Node;
    }

    /// <summary>The queue, with a step a test runs before a case is opened or the last decision is read.</summary>
    private sealed class HookedCaseStore : IReportCaseStore
    {
        public InMemoryReportCaseStore Inner { get; set; } = null!;

        public Func<Task> OnOpen { get; set; } = () => Task.CompletedTask;

        public Func<NodeRef, Task> OnRead { get; set; } = _ => Task.CompletedTask;

        public async Task<ReportCase> AttachAsync(NodeRef target, QxId reportId, DateTimeOffset attachedAt, CancellationToken cancellationToken)
        {
            await OnOpen();
            return await Inner.AttachAsync(target, reportId, attachedAt, cancellationToken);
        }

        public async Task<DateTimeOffset?> LastDecidedAtAsync(NodeRef target, CancellationToken cancellationToken)
        {
            await OnRead(target);
            return await Inner.LastDecidedAtAsync(target, cancellationToken);
        }

        public Task<ReportCase?> GetOpenAsync(NodeRef target, CancellationToken cancellationToken) => Inner.GetOpenAsync(target, cancellationToken);

        public Task<Page<ReportCase>> ListOpenAsync(int limit, string? continuationToken, CancellationToken cancellationToken) => Inner.ListOpenAsync(limit, continuationToken, cancellationToken);

        public Task<ReportDecision> DecideAsync(ReportDecision decision, CancellationToken cancellationToken) => Inner.DecideAsync(decision, cancellationToken);

        public Task<ReportDecision?> GetDecisionAsync(NodeRef target, QxId caseId, CancellationToken cancellationToken) => Inner.GetDecisionAsync(target, caseId, cancellationToken);

        public Task CloseAsync(ReportDecision decision, CancellationToken cancellationToken) => Inner.CloseAsync(decision, cancellationToken);

        public async Task<bool> TryReplaceOpenAsync(ReportCase? read, ReportCase replacement, CancellationToken cancellationToken)
        {
            await OnOpen();
            return await Inner.TryReplaceOpenAsync(read, replacement, cancellationToken);
        }

        public Task<bool> AllLinkedAsync(CancellationToken cancellationToken) => Inner.AllLinkedAsync(cancellationToken);

        public Task MarkAllLinkedAsync(CancellationToken cancellationToken) => Inner.MarkAllLinkedAsync(cancellationToken);
    }
}
