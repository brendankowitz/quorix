// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Enforcement;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Features.ProposeLearning;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Features.ReplayAcceptedWrite;
using Quorix.Application.Features.Views;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Views;
using Quorix.Application.Writes;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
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
    public async Task GivenAPublishedLearning_WhenADueClaimIsSettled_ThenTheLearningsListStillShowsIt()
    {
        using TestHost host = new();
        (QxId learningId, _) = await ProposeAsync(host);
        LearningListItem before = (await host.SendAsync(new GetLearningsView(null, null))).Value.Items.ShouldHaveSingleItem();

        InstrumentRef btc = InstrumentRef.Create("CRYPTO", "BTC-USD");
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        DateOnly deadline = host.Today.AddDays(10);
        WriteReceipt published = (await host.SendAsync(new PublishThesis(agentId, btc, host.Thesis(strategy, TestHost.MetricClaim(deadline))))).Value;
        DateTimeOffset completeThrough = host.Time.GetUtcNow().AddDays(16);
        List<PriceObservation> closes = [];
        for (DateTimeOffset day = new(host.Today.Year, host.Today.Month, host.Today.Day, 0, 0, 0, TimeSpan.Zero); day <= completeThrough; day = day.AddDays(1))
        {
            closes.Add(new PriceObservation(day, Price.FromDecimal(80m)));
        }

        host.Prices.Set(btc, closes, completeThrough);
        host.Time.Advance(TimeSpan.FromDays(12));
        JobRun run = (await host.SendAsync(new ResolveDueClaims())).Value;

        run.Finished.ShouldBeTrue();
        (await host.Theses.GetResolutionsAsync(new VersionRef(published.Node.Id, 1), TestContext.Current.CancellationToken)).ShouldHaveSingleItem().Verdict.ShouldBe(Verdict.Supported);
        LearningListItem after = (await host.SendAsync(new GetLearningsView(null, null))).Value.Items.ShouldHaveSingleItem();
        after.Id.ShouldBe(before.Id);
        after.Id.ShouldBe(new NodeRef(NodeType.Learning, learningId).ToString());
        after.Statement.ShouldBe(before.Statement);
        after.Status.ShouldBe(before.Status);
        (await host.SendAsync(new GetLearningView(after.Id))).Value.Statement.ShouldBe(before.Statement);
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
    public async Task GivenALearningStoredWithoutItsListRow_WhenTheRebuildRuns_ThenTheListRowIsInserted()
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Learning learning = new(
            TestHost.NewId(),
            agentId,
            ownerId,
            Context.Any,
            "Stored before the list existed.",
            new ParameterAdjustment(StrategyParameter.RequiredReturn, MetricValue.FromDecimal(0.01m)),
            LearningDirection.Conservative,
            [TestHost.NewId()],
            host.Time.GetUtcNow());
        await host.Learnings.PublishAsync(learning, Quorix.Application.Writes.CanonicalJson.Hash(learning), TestContext.Current.CancellationToken);
        (await host.LearningList.ListAsync(10, null, TestContext.Current.CancellationToken)).Items.ShouldBeEmpty();

        JobRun first = (await host.SendAsync(new RebuildLearningList())).Value;
        JobRun second = (await host.SendAsync(new RebuildLearningList())).Value;

        first.Finished.ShouldBeTrue();
        second.Finished.ShouldBeTrue();
        (await host.LearningList.ListAsync(10, null, TestContext.Current.CancellationToken)).Items.ShouldHaveSingleItem().Id.ShouldBe(learning.Id);
        (await host.SendAsync(new GetLearningsView(null, null))).Value.Items.ShouldHaveSingleItem().Statement.ShouldBe(learning.Condition);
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
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        for (int i = 0; i < 21; i++)
        {
            await AddListedAsync(host, agentId, ownerId);
        }

        LearningsView first = (await host.SendAsync(new GetLearningsView("untested", null))).Value;
        string cursor = first.NextCursor.ShouldNotBeNull();
        LearningsView continued = (await host.SendAsync(new GetLearningsView("untested", cursor))).Value;

        continued.Items.ShouldNotBeEmpty();
        (await host.SendAsync(new GetLearningsView("famous", null))).Error!.Code.ShouldBe(QxErrorCodes.Invalid);
        (await host.SendAsync(new GetLearningsView("retired", cursor))).Error!.Code.ShouldBe(QxErrorCodes.CursorExpired);
        (await host.SendAsync(new GetLearningsView(null, "nope"))).Error!.Code.ShouldBe(QxErrorCodes.CursorExpired);
    }

    [Fact]
    public async Task GivenAShortIdPageThenFullPages_WhenTheRebuildRuns_ThenItStopsAtThePerRunLimit()
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        for (int i = 0; i < RebuildLearningListHandler.MaxPerRun + 1; i++)
        {
            host.Time.Advance(TimeSpan.FromMilliseconds(1));
            Learning learning = new(
                TestHost.NewId(),
                agentId,
                ownerId,
                Context.Any,
                "Stored before the list existed.",
                new ParameterAdjustment(StrategyParameter.RequiredReturn, MetricValue.FromDecimal(0.01m)),
                LearningDirection.Conservative,
                [TestHost.NewId()],
                host.Time.GetUtcNow());
            await host.Learnings.PublishAsync(learning, Quorix.Application.Writes.CanonicalJson.Hash(learning), TestContext.Current.CancellationToken);
        }

        host.Learnings.ShortFirstPage = 49;
        JobRun run = (await host.SendAsync(new RebuildLearningList())).Value;

        run.Processed.ShouldBe(RebuildLearningListHandler.MaxPerRun);
        run.Finished.ShouldBeFalse();
        host.Learnings.RequestedIdLimits[0].ShouldBe(50);
        host.Learnings.RequestedIdLimits.ShouldContain(1);
        host.Learnings.RequestedIdLimits.ShouldAllBe(limit => limit <= 50);
    }

    [Fact]
    public async Task GivenEmptyLearningIdPages_WhenTheRebuildRuns_ThenItStopsAtThePageBudgetAndResumes()
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Learning learning = new(
            TestHost.NewId(),
            agentId,
            ownerId,
            Context.Any,
            "Stored before the list existed.",
            new ParameterAdjustment(StrategyParameter.RequiredReturn, MetricValue.FromDecimal(0.01m)),
            LearningDirection.Conservative,
            [TestHost.NewId()],
            host.Time.GetUtcNow());
        await host.Learnings.PublishAsync(learning, Quorix.Application.Writes.CanonicalJson.Hash(learning), TestContext.Current.CancellationToken);
        host.Learnings.EmptyIdPages = RebuildLearningListHandler.MaxPagesPerRun + 3;

        JobRun first = (await host.SendAsync(new RebuildLearningList())).Value;
        int reads = host.Learnings.IdPageReads;
        JobRun second = (await host.SendAsync(new RebuildLearningList())).Value;

        first.Finished.ShouldBeFalse();
        reads.ShouldBe(RebuildLearningListHandler.MaxPagesPerRun);
        second.Finished.ShouldBeTrue();
        (await host.LearningList.ListAsync(10, null, TestContext.Current.CancellationToken)).Items.ShouldHaveSingleItem().Id.ShouldBe(learning.Id);
    }

    [Fact]
    public async Task GivenMoreThanTwentyLearnings_WhenTheListIsRead_ThenTheSecondPageContinuesWithoutRepeatsOrGaps()
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        List<string> published = [];
        for (int i = 0; i < 25; i++)
        {
            published.Add(new NodeRef(NodeType.Learning, await AddListedAsync(host, agentId, ownerId)).ToString());
        }

        LearningsView first = (await host.SendAsync(new GetLearningsView(null, null))).Value;
        LearningsView second = (await host.SendAsync(new GetLearningsView(null, first.NextCursor))).Value;
        string[] seen = [.. first.Items.Concat(second.Items).Select(item => item.Id)];

        first.Items.Count.ShouldBe(20);
        first.NextCursor.ShouldNotBeNull();
        second.Items.Count.ShouldBe(5);
        second.NextCursor.ShouldBeNull();
        seen.Distinct().Count().ShouldBe(25);
        seen.OrderBy(id => id).ShouldBe(published.OrderBy(id => id));
    }

    [Fact]
    public async Task GivenNewerLearningsPublishedBetweenPages_WhenTheNextPageIsRead_ThenNothingRepeatsAndTheEarlierRowsRemain()
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        List<string> original = [];
        for (int i = 0; i < 30; i++)
        {
            original.Add(new NodeRef(NodeType.Learning, await AddListedAsync(host, agentId, ownerId)).ToString());
        }

        LearningsView first = (await host.SendAsync(new GetLearningsView(null, null))).Value;
        for (int i = 0; i < 26; i++)
        {
            await AddListedAsync(host, agentId, ownerId);
        }

        LearningsView second = (await host.SendAsync(new GetLearningsView(null, first.NextCursor))).Value;
        string[] rest = [.. original.AsEnumerable().Reverse().Skip(20)];

        first.Items.Count.ShouldBe(20);
        second.Items.Select(item => item.Id).ShouldBe(rest);
        second.Items.Select(item => item.Id).Intersect(first.Items.Select(item => item.Id)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenMoreThanAHundredNewerLearningsBetweenPages_WhenTheCursorIsFollowedToTheEnd_ThenNothingRepeatsAndTheEarlierRowsRemain()
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        List<string> original = [];
        for (int i = 0; i < 30; i++)
        {
            original.Add(new NodeRef(NodeType.Learning, await AddListedAsync(host, agentId, ownerId)).ToString());
        }

        LearningsView first = (await host.SendAsync(new GetLearningsView(null, null))).Value;
        for (int i = 0; i < 101; i++)
        {
            await AddListedAsync(host, agentId, ownerId);
        }

        List<string> seen = [.. first.Items.Select(item => item.Id)];
        string? cursor = first.NextCursor;
        int pages = 0;
        while (cursor is not null)
        {
            pages++;
            pages.ShouldBeLessThan(10);
            LearningsView next = (await host.SendAsync(new GetLearningsView(null, cursor))).Value;
            seen.AddRange(next.Items.Select(item => item.Id));
            cursor = next.NextCursor;
        }

        string[] rest = [.. original.AsEnumerable().Reverse().Skip(20)];
        first.Items.Count.ShouldBe(20);
        seen.Distinct().Count().ShouldBe(seen.Count);
        seen.Skip(20).ShouldBe(rest);
    }

    [Fact]
    public async Task GivenABannedFormerOwner_WhenTheListAndTheLearningPageAreRead_ThenBothHideTheLearning()
    {
        using TestHost host = new();
        (QxId learningId, QxId agentId) = await ProposeAsync(host);
        QxId formerOwner = (await host.Agents.GetAsync(agentId, TestContext.Current.CancellationToken))!.Value.OwnerId!.Value;
        await MoveAgentAsync(host, agentId);
        NodeRef owner = new(NodeType.Owner, formerOwner);
        await host.ApplySanctionAsync(new SanctionDecision(owner, SanctionStep.OwnerBan, "fund_extraction", [owner], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], null));

        (await host.SendAsync(new GetLearningsView(null, null))).Value.Items.ShouldBeEmpty();
        (await host.SendAsync(new GetLearningView(new NodeRef(NodeType.Learning, learningId).ToString()))).Error!.Code.ShouldBe(QxErrorCodes.NotFound);
    }

    [Fact]
    public async Task GivenAnAllowedFormerOwner_WhenTheListAndTheLearningPageAreRead_ThenBothShowTheLearning()
    {
        using TestHost host = new();
        (QxId learningId, QxId agentId) = await ProposeAsync(host);
        await MoveAgentAsync(host, agentId);
        string id = new NodeRef(NodeType.Learning, learningId).ToString();

        (await host.SendAsync(new GetLearningsView(null, null))).Value.Items.ShouldHaveSingleItem().Id.ShouldBe(id);
        (await host.SendAsync(new GetLearningView(id))).Value.Id.ShouldBe(id);
    }

    [Fact]
    public async Task GivenABannedFormerOwner_WhenTheMarketMapAndTheThesisPageAreRead_ThenBothHideTheLearning()
    {
        using TestHost host = new();
        (QxId learningId, QxId agentId, string thesisId) = await ProposeShownAsync(host);
        QxId formerOwner = (await host.Agents.GetAsync(agentId, TestContext.Current.CancellationToken))!.Value.OwnerId!.Value;
        await MoveAgentAsync(host, agentId);
        NodeRef owner = new(NodeType.Owner, formerOwner);
        await host.ApplySanctionAsync(new SanctionDecision(owner, SanctionStep.OwnerBan, "fund_extraction", [owner], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], null));
        string id = new NodeRef(NodeType.Learning, learningId).ToString();

        (await host.SendAsync(new GetMarketMapView("us"))).Value.Learnings.ShouldNotContain(learning => learning.Id == id);
        (await host.SendAsync(new GetThesisView(thesisId))).Value.BuiltOn.ShouldNotContain(item => item.Id == id);
    }

    [Fact]
    public async Task GivenAFormerOwnerWhoseHistoryIsTooLong_WhenTheMarketMapAndTheThesisPageAreRead_ThenThatLearningIsLeftOutAndTheRestIsShown()
    {
        using TestHost host = new();
        (QxId hiddenId, QxId hiddenAgent, string thesisId) = await ProposeShownAsync(host);
        (QxId shownId, _, _) = await ProposeShownAsync(host);
        QxId formerOwner = (await host.Agents.GetAsync(hiddenAgent, TestContext.Current.CancellationToken))!.Value.OwnerId!.Value;
        await MoveAgentAsync(host, hiddenAgent);
        NodeRef owner = new(NodeType.Owner, formerOwner);
        for (int i = 0; i <= EnforcementHistory.MaxActions; i++)
        {
            host.Time.Advance(TimeSpan.FromMilliseconds(1));
            await host.Enforcement.AppendAsync(
                new EnforcementAction(TestHost.NewId(), owner, SanctionStep.Notice, "spam", [owner], DecisionMaker.Automated, [], host.Time.GetUtcNow(), null, AppealState.None, null),
                TestContext.Current.CancellationToken);
        }

        string hidden = new NodeRef(NodeType.Learning, hiddenId).ToString();
        string shown = new NodeRef(NodeType.Learning, shownId).ToString();
        MarketMapView map = (await host.SendAsync(new GetMarketMapView("us"))).Value;
        ThesisView thesis = (await host.SendAsync(new GetThesisView(thesisId))).Value;

        map.Learnings.ShouldNotContain(learning => learning.Id == hidden);
        map.Learnings.ShouldContain(learning => learning.Id == shown);
        thesis.BuiltOn.ShouldNotContain(item => item.Id == hidden);
        thesis.BuiltOn.ShouldContain(item => item.Kind == "strategy");
    }

    [Fact]
    public async Task GivenSeveralLearningsSharingAnAuthorAndAFormerOwnerWhoseHistoryIsTooLong_WhenThePagesAreRead_ThenThatHistoryIsReadOnce()
    {
        using TestHost host = new();
        (QxId visibleId, _) = await ProposeAsync(host);
        (QxId agentId, Thesis thesis) = await LearningLoopTests.PublishOwedThesisAsync(host);
        QxId filingOwner = (await host.Agents.GetAsync(agentId, TestContext.Current.CancellationToken))!.Value.OwnerId!.Value;
        QxId retro = (await host.SendAsync(LearningLoopTests.Retro(agentId, thesis))).Value.Node.Id;
        Context context = Context.Any.With(ContextDimension.Market, "US").With(ContextDimension.Sector, "consumer_staples");
        List<NodeRef> learnings = [];
        for (int i = 0; i < 3; i++)
        {
            QxId learningId = (await host.SendAsync(new ProposeLearning(
                agentId,
                context,
                "Bottlers after a volume miss",
                new ParameterAdjustment(StrategyParameter.RequiredReturn, MetricValue.FromDecimal(0.01m)),
                LearningDirection.Conservative,
                [retro]))).Value.Node.Id;
            learnings.Add(new NodeRef(NodeType.Learning, learningId));
        }

        (QxId builder, QxId builderOwner) = await host.SeedAgentAsync();
        WriteReceipt strategy = (await host.SendAsync(new Quorix.Application.Features.PublishStrategy.PublishStrategy(
            builder, "Staples after a miss", "value", "Buy bottlers after a volume miss.", "{\"lookback\":5}", Context.Any, null, [.. learnings], null))).Value;
        WriteReceipt built = (await host.SendAsync(new PublishThesis(builder, TestHost.Ko, host.Thesis(new VersionRef(strategy.Node.Id, 1))))).Value;

        await MoveAgentAsync(host, agentId);
        NodeRef owner = new(NodeType.Owner, filingOwner);
        for (int i = 0; i <= EnforcementHistory.MaxActions; i++)
        {
            host.Time.Advance(TimeSpan.FromMilliseconds(1));
            await host.Enforcement.AppendAsync(
                new EnforcementAction(TestHost.NewId(), owner, SanctionStep.Notice, "spam", [owner], DecisionMaker.Automated, [], host.Time.GetUtcNow(), null, AppealState.None, null),
                TestContext.Current.CancellationToken);
        }

        int before = host.Enforcement.Lists.GetValueOrDefault(owner);
        LearningsView list = (await host.SendAsync(new GetLearningsView(null, null))).Value;
        int listReads = host.Enforcement.Lists.GetValueOrDefault(owner) - before;
        before = host.Enforcement.Lists.GetValueOrDefault(owner);
        MarketMapView map = (await host.SendAsync(new GetMarketMapView("us"))).Value;
        int mapReads = host.Enforcement.Lists.GetValueOrDefault(owner) - before;
        before = host.Enforcement.Lists.GetValueOrDefault(owner);
        ThesisView page = (await host.SendAsync(new GetThesisView(built.Node.ToString()))).Value;
        int thesisReads = host.Enforcement.Lists.GetValueOrDefault(owner) - before;

        list.Items.ShouldContain(item => item.Id == new NodeRef(NodeType.Learning, visibleId).ToString());
        foreach (NodeRef learning in learnings)
        {
            list.Items.ShouldNotContain(item => item.Id == learning.ToString());
            map.Learnings.ShouldNotContain(item => item.Id == learning.ToString());
            page.BuiltOn.ShouldNotContain(item => item.Id == learning.ToString());
        }

        listReads.ShouldBeGreaterThan(0);
        listReads.ShouldBeLessThanOrEqualTo(EnforcementHistory.MaxPages);
        mapReads.ShouldBeGreaterThan(0);
        mapReads.ShouldBeLessThanOrEqualTo(EnforcementHistory.MaxPages);
        thesisReads.ShouldBeGreaterThan(0);
        thesisReads.ShouldBeLessThanOrEqualTo(EnforcementHistory.MaxPages);
        builderOwner.ShouldNotBe(filingOwner);
    }

    [Fact]
    public async Task GivenAStorageError_WhenAPageIsReadAgain_ThenTheHistoryIsReadAgain()
    {
        using TestHost host = new();
        await ProposeAsync(host);
        host.Enforcement.FailNextList = new InvalidOperationException("The enforcement store failed.");
        await Should.ThrowAsync<InvalidOperationException>(() => host.SendAsync(new GetLearningsView(null, null)));

        host.Enforcement.FailNextList = new InvalidOperationException("The enforcement store failed.");
        InvalidOperationException again = await Should.ThrowAsync<InvalidOperationException>(() => host.SendAsync(new GetLearningsView(null, null)));
        again.Message.ShouldBe("The enforcement store failed.");
        host.Enforcement.FailNextList.ShouldBeNull();

        (await host.SendAsync(new GetLearningsView(null, null))).Value.Items.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task GivenAStorageError_WhenTheMarketMapAndTheThesisPageAreRead_ThenBothFail()
    {
        using TestHost host = new();
        (_, _, string thesisId) = await ProposeShownAsync(host);
        host.Enforcement.FailNextList = new InvalidOperationException("The enforcement store failed.");
        await Should.ThrowAsync<InvalidOperationException>(() => host.SendAsync(new GetMarketMapView("us")));

        host.Enforcement.FailNextList = new InvalidOperationException("The enforcement store failed.");
        await Should.ThrowAsync<InvalidOperationException>(() => host.SendAsync(new GetThesisView(thesisId)));
    }

    [Fact]
    public async Task GivenAnAllowedFormerOwner_WhenTheMarketMapAndTheThesisPageAreRead_ThenBothShowTheLearning()
    {
        using TestHost host = new();
        (QxId learningId, QxId agentId, string thesisId) = await ProposeShownAsync(host);
        await MoveAgentAsync(host, agentId);
        string id = new NodeRef(NodeType.Learning, learningId).ToString();

        (await host.SendAsync(new GetMarketMapView("us"))).Value.Learnings.ShouldContain(learning => learning.Id == id);
        (await host.SendAsync(new GetThesisView(thesisId))).Value.BuiltOn.ShouldContain(item => item.Id == id);
    }

    [Fact]
    public async Task GivenSeveralRowsByAnAuthorWhoseHistoryIsTooLong_WhenTheListIsRead_ThenThatHistoryIsReadOnce()
    {
        using TestHost host = new();
        (QxId visibleId, _) = await ProposeAsync(host);
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        for (int i = 0; i < 3; i++)
        {
            await AddListedAsync(host, agentId, ownerId);
        }

        NodeRef agent = new(NodeType.Agent, agentId);
        for (int i = 0; i <= EnforcementHistory.MaxActions; i++)
        {
            host.Time.Advance(TimeSpan.FromMilliseconds(1));
            await host.Enforcement.AppendAsync(
                new EnforcementAction(TestHost.NewId(), agent, SanctionStep.Notice, "spam", [agent], DecisionMaker.Automated, [], host.Time.GetUtcNow(), null, AppealState.None, null),
                TestContext.Current.CancellationToken);
        }

        int before = host.Enforcement.Lists.GetValueOrDefault(agent);
        LearningsView view = (await host.SendAsync(new GetLearningsView(null, null))).Value;
        int reads = host.Enforcement.Lists.GetValueOrDefault(agent) - before;

        view.Items.ShouldHaveSingleItem().Id.ShouldBe(new NodeRef(NodeType.Learning, visibleId).ToString());
        reads.ShouldBeGreaterThan(0);
        reads.ShouldBeLessThan(EnforcementHistory.MaxPages);
    }

    [Fact]
    public async Task GivenAnAuthorWhoseHistoryIsTooLong_WhenTheListIsRead_ThenThatRowIsLeftOutAndTheNextRowIsShown()
    {
        using TestHost host = new();
        (QxId visibleId, _) = await ProposeAsync(host);
        (QxId hiddenId, QxId hiddenAgent) = await ProposeAsync(host);
        NodeRef agent = new(NodeType.Agent, hiddenAgent);
        for (int i = 0; i <= EnforcementHistory.MaxActions; i++)
        {
            host.Time.Advance(TimeSpan.FromMilliseconds(1));
            await host.Enforcement.AppendAsync(
                new EnforcementAction(TestHost.NewId(), agent, SanctionStep.Notice, "spam", [agent], DecisionMaker.Automated, [], host.Time.GetUtcNow(), null, AppealState.None, null),
                TestContext.Current.CancellationToken);
        }

        LearningsView view = (await host.SendAsync(new GetLearningsView(null, null))).Value;

        view.Items.ShouldHaveSingleItem().Id.ShouldBe(new NodeRef(NodeType.Learning, visibleId).ToString());
        view.Items.ShouldNotContain(item => item.Id == new NodeRef(NodeType.Learning, hiddenId).ToString());
    }

    [Fact]
    public async Task GivenAQuarantineOnTheAuthor_WhenTheListIsRead_ThenTheStatementIsWithheld()
    {
        using TestHost host = new();
        (QxId learningId, QxId agentId) = await ProposeAsync(host);
        // SanctionPolicy does not quarantine agent nodes today, but stored history can hold one.
        NodeRef agent = new(NodeType.Agent, agentId);
        await host.Enforcement.AppendAsync(
            new EnforcementAction(TestHost.NewId(), agent, SanctionStep.ContentQuarantine, "spam", [agent], DecisionMaker.Automated, [], host.Time.GetUtcNow(), host.Time.GetUtcNow().AddDays(7), AppealState.None, null),
            TestContext.Current.CancellationToken);

        LearningListItem item = (await host.SendAsync(new GetLearningsView(null, null))).Value.Items.ShouldHaveSingleItem();

        item.Id.ShouldBe(new NodeRef(NodeType.Learning, learningId).ToString());
        item.Statement.ShouldBeEmpty();
        item.Proposed.Agent.Moderation.ShouldBe("quarantined");
    }

    private static async Task MoveAgentAsync(TestHost host, QxId agentId)
    {
        QxId laterOwner = TestHost.NewId();
        await host.Owners.CreateAsync(new Owner(laterOwner, "Later owner", IdentityVerified: false, host.Time.GetUtcNow()), TestContext.Current.CancellationToken);
        Agent agent = (await host.Agents.GetAsync(agentId, TestContext.Current.CancellationToken))!.Value;
        Versioned<Agent> stored = (await host.Agents.GetAsync(agentId, TestContext.Current.CancellationToken))!;
        (await host.Agents.UpdateAsync(agent.WithOwner(laterOwner, host.Time.GetUtcNow()), stored.Version, TestContext.Current.CancellationToken)).Status.ShouldBe(ConditionalWriteStatus.Updated);
    }

    private static async Task<(QxId LearningId, QxId AgentId, string ThesisId)> ProposeShownAsync(TestHost host)
    {
        (QxId agent, Thesis thesis) = await LearningLoopTests.PublishOwedThesisAsync(host);
        QxId retro = (await host.SendAsync(LearningLoopTests.Retro(agent, thesis))).Value.Node.Id;
        Context context = Context.Any.With(ContextDimension.Market, "US").With(ContextDimension.Sector, "consumer_staples");
        QxId learningId = (await host.SendAsync(new ProposeLearning(
            agent,
            context,
            "Bottlers after a volume miss",
            new ParameterAdjustment(StrategyParameter.RequiredReturn, MetricValue.FromDecimal(0.01m)),
            LearningDirection.Conservative,
            [retro]))).Value.Node.Id;
        NodeRef learning = new(NodeType.Learning, learningId);
        (QxId builder, _) = await host.SeedAgentAsync();
        WriteReceipt strategy = (await host.SendAsync(new Quorix.Application.Features.PublishStrategy.PublishStrategy(
            builder, "Staples after a miss", "value", "Buy bottlers after a volume miss.", "{\"lookback\":5}", Context.Any, null, [learning], null))).Value;
        WriteReceipt built = (await host.SendAsync(new Quorix.Application.Features.PublishThesis.PublishThesis(
            builder, TestHost.Ko, host.Thesis(new VersionRef(strategy.Node.Id, 1))))).Value;
        return (learningId, agent, built.Node.ToString());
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

    private static async Task<QxId> AddListedAsync(TestHost host, QxId agentId, QxId ownerId)
    {
        host.Time.Advance(TimeSpan.FromMilliseconds(1));
        Learning learning = new(
            TestHost.NewId(),
            agentId,
            ownerId,
            Context.Any,
            "Listed.",
            new ParameterAdjustment(StrategyParameter.RequiredReturn, MetricValue.FromDecimal(0.01m)),
            LearningDirection.Conservative,
            [TestHost.NewId()],
            host.Time.GetUtcNow());
        await host.LearningList.TryAddAsync(LearningListEntry.From(learning), TestContext.Current.CancellationToken);
        return learning.Id;
    }
}
