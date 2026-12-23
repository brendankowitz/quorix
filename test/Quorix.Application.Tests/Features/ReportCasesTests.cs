// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Quorix.Application.Configuration;
using Quorix.Application.Enforcement;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Features.ModerationReports;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Features.Report;
using Quorix.Application.Results;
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
        await rules.OpenAsync(new ContentReport(TestHost.NewId(), agent, reporter, TestHost.NewId(), ReportReason.Spam, null, host.Time.GetUtcNow()), Ct);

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
        await host.ReportCases.DecideAsync(new ReportDecision(caseId, thesis, ReportOutcome.Dismissed, null, TestHost.NewId(), host.Time.GetUtcNow(), TestHost.RulesVersion, null, null, null), Ct);
        await host.ReportCases.CloseAsync(thesis, caseId, Ct);
        host.Time.Advance(TimeSpan.FromHours(1));
        ContentReport late = new(TestHost.NewId(), thesis, reporter, TestHost.NewId(), ReportReason.Spam, null, host.Time.GetUtcNow());
        await host.Reports.AddAsync(late, Ct);

        // Act
        await host.SendAsync(new RebuildReportCases());

        // Assert
        (await host.ReportCases.GetOpenAsync(thesis, Ct)).ShouldNotBeNull().Id.ShouldBe(late.Id);
    }

    // The catalog lists the instrument, so a removed thesis still exists for readers, with its text withheld.
    private static TestHost Host() => new(b =>
        b.RegisterInstance(new MarketCatalog { Instruments = [new Instrument(TestHost.Ko, AssetClass.Equity, "USD", 1)] }));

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
}
