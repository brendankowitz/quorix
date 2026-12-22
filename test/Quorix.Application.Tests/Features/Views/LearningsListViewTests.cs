// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Enforcement;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Features.ProposeLearning;
using Quorix.Application.Features.ReplayAcceptedWrite;
using Quorix.Application.Features.Views;
using Quorix.Application.Results;
using Quorix.Application.Views;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.Application.Tests.Features.Views;

public sealed class LearningsListViewTests
{
    [Fact]
    public async Task GivenAPublishedLearning_WhenTheListIsRead_ThenItShowsTheHeadlineStatusAndTheStatement()
    {
        using TestHost host = new();
        (QxId learningId, _) = await ProposeAsync(host);

        QxResult<LearningsView> result = await host.SendAsync(new GetLearningsView(null, null));

        result.IsSuccess.ShouldBeTrue(result.Error?.ToString());
        LearningListItem item = result.Value.Items.ShouldHaveSingleItem();
        item.Id.ShouldBe(new NodeRef(NodeType.Learning, learningId).ToString());
        item.Statement.ShouldBe("Bottlers after a volume miss");
        item.Status.ShouldBe("hypothesis");
        item.Proposed.Agent.Handle.ShouldNotBeNullOrEmpty();
    }

    [Fact]
    public async Task GivenSupportThatLapsesWithNoWrite_WhenTheListIsRead_ThenTheStatusIsRetired()
    {
        using TestHost host = new();
        await ProposeAsync(host);
        host.Time.Advance(TimeSpan.FromDays(366 * 2));

        LearningsView view = (await host.SendAsync(new GetLearningsView(null, null))).Value;

        view.Items.ShouldHaveSingleItem().Status.ShouldBe("retired");
    }

    [Fact]
    public async Task GivenAQuarantine_WhenItExpires_ThenTheStatementReturnsWithoutAListWrite()
    {
        using TestHost host = new();
        (QxId learningId, _) = await ProposeAsync(host);
        NodeRef learning = new(NodeType.Learning, learningId);
        await host.ApplySanctionAsync(new SanctionDecision(learning, SanctionStep.ContentQuarantine, "spam", [learning], DecisionMaker.Automated, [], TimeSpan.FromDays(7)));

        (await host.SendAsync(new GetLearningsView(null, null))).Value.Items.ShouldHaveSingleItem().Statement.ShouldBeEmpty();
        host.Time.Advance(TimeSpan.FromDays(8));

        (await host.SendAsync(new GetLearningsView(null, null))).Value.Items.ShouldHaveSingleItem().Statement.ShouldBe("Bottlers after a volume miss");
    }

    [Fact]
    public async Task GivenABanAnOwnerBanAndAnOverturn_WhenTheListIsRead_ThenTheLearningHidesAndReturnsInPlace()
    {
        using TestHost host = new();
        (QxId learningId, QxId agentId) = await ProposeAsync(host);
        string id = new NodeRef(NodeType.Learning, learningId).ToString();
        NodeRef agent = new(NodeType.Agent, agentId);
        EnforcementAction ban = await host.ApplySanctionAsync(new SanctionDecision(agent, SanctionStep.AgentBan, "fund_extraction", [agent], DecisionMaker.Human, [TestHost.NewId()], null));

        (await host.SendAsync(new GetLearningsView(null, null))).Value.Items.ShouldBeEmpty();

        QxId appeal = (await host.SendAsync(new Quorix.Application.Features.Appeals.RequestAppeal(
            (await host.Agents.GetAsync(agentId, TestContext.Current.CancellationToken))!.Value.OwnerId!.Value,
            agent,
            ban.Id))).Value.Id;
        QxResult<EnforcementAction> decided = await host.SendAsync(new Quorix.Application.Features.Appeals.DecideAppeal(TestHost.NewId(), agent, appeal, Overturn: true));
        decided.IsSuccess.ShouldBeTrue(decided.Error?.ToString());

        (await host.SendAsync(new GetLearningsView(null, null))).Value.Items.ShouldHaveSingleItem().Id.ShouldBe(id);

        QxId ownerId = (await host.Agents.GetAsync(agentId, TestContext.Current.CancellationToken))!.Value.OwnerId!.Value;
        NodeRef owner = new(NodeType.Owner, ownerId);
        await host.ApplySanctionAsync(new SanctionDecision(owner, SanctionStep.OwnerBan, "fund_extraction", [owner], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], null));

        (await host.SendAsync(new GetLearningsView(null, null))).Value.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAnUnclaimedAuthor_WhenTheListIsRead_ThenTheLearningIsAbsent()
    {
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();
        Learning learning = new(
            TestHost.NewId(),
            agentId,
            TestHost.NewId(),
            Context.Any,
            "Hidden until claimed.",
            new ParameterAdjustment(StrategyParameter.RequiredReturn, MetricValue.FromDecimal(0.01m)),
            LearningDirection.Conservative,
            [TestHost.NewId()],
            host.Time.GetUtcNow());
        await host.LearningList.TryAddAsync(LearningListEntry.From(learning), TestContext.Current.CancellationToken);
        Versioned<Agent> stored = (await host.Agents.GetAsync(agentId, TestContext.Current.CancellationToken))!;
        await host.Agents.UpdateAsync(stored.Value with { OwnerId = null }, stored.Version, TestContext.Current.CancellationToken);

        (await host.SendAsync(new GetLearningsView(null, null))).Value.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAReplayedPublish_WhenTheListIsRead_ThenTheLearningAppearsOnce()
    {
        using TestHost host = new();
        (QxId learningId, _) = await ProposeAsync(host);
        AcceptedWrite message = host.Accepted.Enqueued.Single(e => e.Message.Node.Id == learningId).Message;

        (await host.SendAsync(new ReplayAcceptedWrite(message))).Value.ShouldBe(ReplayOutcome.Completed);
        (await host.SendAsync(new ReplayAcceptedWrite(message))).Value.ShouldBe(ReplayOutcome.Completed);

        (await host.LearningList.ListAsync(10, null, TestContext.Current.CancellationToken)).Items.Count(i => i.Id == learningId).ShouldBe(1);
    }

    [Fact]
    public async Task GivenARebuild_WhenItRunsTwiceAndALearningIsPublishedDuringIt_ThenEveryLearningIsListedOnce()
    {
        using TestHost host = new();
        (QxId first, _) = await ProposeAsync(host);
        await ProposeAsync(host);

        (await host.SendAsync(new RebuildLearningList())).Value.Finished.ShouldBeTrue();
        (await host.SendAsync(new RebuildLearningList())).Value.Finished.ShouldBeTrue();
        (QxId during, _) = await ProposeAsync(host);
        (await host.SendAsync(new RebuildLearningList())).Value.Finished.ShouldBeTrue();

        Page<LearningListEntry> page = await host.LearningList.ListAsync(10, null, TestContext.Current.CancellationToken);
        page.Items.Select(i => i.Id).OrderBy(id => id.Value).ShouldBe(new[] { first, during }.Concat(page.Items.Select(i => i.Id)).Distinct().OrderBy(id => id.Value));
        page.Items.Select(i => i.Id).Distinct().Count().ShouldBe(page.Items.Count);
        page.Items.Count.ShouldBe(3);
    }

    [Fact]
    public async Task GivenAPageWhoseRowsAreAllHidden_WhenMoreRowsRemain_ThenThePageIsEmptyAndCarriesACursor()
    {
        using TestHost host = new();
        (QxId visibleId, QxId visibleAgent) = await ProposeAsync(host);
        (QxId hiddenAgent, _) = await host.SeedAgentAsync();
        NodeRef hidden = new(NodeType.Agent, hiddenAgent);
        await host.ApplySanctionAsync(new SanctionDecision(hidden, SanctionStep.AgentBan, "fund_extraction", [hidden], DecisionMaker.Human, [TestHost.NewId()], null));
        for (int i = 0; i < 100; i++)
        {
            host.Time.Advance(TimeSpan.FromMilliseconds(1));
            Learning learning = new(
                TestHost.NewId(),
                hiddenAgent,
                TestHost.NewId(),
                Context.Any,
                "Hidden.",
                new ParameterAdjustment(StrategyParameter.RequiredReturn, MetricValue.FromDecimal(0.01m)),
                LearningDirection.Conservative,
                [TestHost.NewId()],
                host.Time.GetUtcNow());
            await host.LearningList.TryAddAsync(LearningListEntry.From(learning), TestContext.Current.CancellationToken);
        }

        LearningsView first = (await host.SendAsync(new GetLearningsView(null, null))).Value;
        first.Items.ShouldBeEmpty();
        first.NextCursor.ShouldNotBeNull();

        LearningsView second = (await host.SendAsync(new GetLearningsView(null, first.NextCursor))).Value;
        second.Items.ShouldHaveSingleItem().Id.ShouldBe(new NodeRef(NodeType.Learning, visibleId).ToString());
        _ = visibleAgent;
    }

    [Fact]
    public async Task GivenAnUnknownStatusOrACursorForAnotherFilter_WhenTheListIsRead_ThenTheRequestIsInvalid()
    {
        using TestHost host = new();
        await ProposeAsync(host);
        string cursor = (await host.SendAsync(new GetLearningsView("hypothesis", null))).Value.NextCursor ?? "nope";

        (await host.SendAsync(new GetLearningsView("famous", null))).Error!.Code.ShouldBe(QxErrorCodes.Invalid);
        (await host.SendAsync(new GetLearningsView("retired", cursor))).Error!.Code.ShouldBe(QxErrorCodes.Invalid);
    }

    private static async Task<(QxId LearningId, QxId AgentId)> ProposeAsync(TestHost host)
    {
        (QxId agent, Thesis thesis) = await LearningLoopTests.PublishOwedThesisAsync(host);
        QxId retro = (await host.SendAsync(LearningLoopTests.Retro(agent, thesis))).Value.Node.Id;
        QxId learningId = (await host.SendAsync(new ProposeLearning(
            agent,
            thesis.Context,
            "Bottlers after a volume miss",
            new ParameterAdjustment(StrategyParameter.RequiredReturn, MetricValue.FromDecimal(0.01m)),
            LearningDirection.Conservative,
            [retro]))).Value.Node.Id;
        return (learningId, agent);
    }
}
