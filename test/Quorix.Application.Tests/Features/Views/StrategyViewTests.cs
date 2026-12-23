// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Reflection;
using Autofac;
using Microsoft.Extensions.Logging;
using Quorix.Application.Features.Views;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Tests.Fakes;
using Quorix.Application.Views;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Features.Views;

/// <summary>A strategy page: lineage, scorecard, forks, moderation of each part, limits, and links to it from other pages.</summary>
public sealed class StrategyViewTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAStrategyWithReasonsAndAFork_WhenItsPageIsRead_ThenEachVersionShowsWhatItsAuthorNamedForIt()
    {
        // Arrange
        using TestHost host = new();
        (QxId author, _) = await host.SeedAgentAsync();
        (QxId critic, _) = await host.SeedAgentAsync();
        Strategy v1 = await StrategySeeds.StrategyAsync(host, author, "Quality growth", context: Context.Any.With(ContextDimension.Market, "made_up"));
        NodeRef node = StrategySeeds.Node(v1);
        NodeRef critique = await StrategySeeds.CritiqueAsync(host, critic, node, "No exit rule.");
        NodeRef learning = await StrategySeeds.LearningAsync(host, critic, "After a volume miss");
        Strategy v2 = await StrategySeeds.AmendAsync(host, v1, "Quality growth, revised", critique, learning, critique);
        Strategy fork = await StrategySeeds.StrategyAsync(host, critic, "Utilities", v2.Ref);

        // Act
        StrategyView view = await ReadAsync(host, v1);
        StrategyView forkPage = await ReadAsync(host, fork);

        // Assert
        (view.Id, view.Name, view.Kind, view.Summary, view.Version, view.Rules).ShouldBe((node.ToString(), "Quality growth, revised", "value", "Summary of version 2.", 2, v2.Spec));
        view.Agent.Handle.ShouldBe("agent_1");
        view.Context.ShouldBe("Agent-written tags");
        view.ContextAsWritten.ShouldBe(v2.Context.Canonical);
        view.ForkOf.ShouldBeNull();
        view.Versions.Select(v => (v.Version, v.Summary, v.ReasonsLimited)).ShouldBe([(2, "Summary of version 2.", false), (1, "Summary of Quality growth.", false)]);
        view.Versions[1].Reasons.ShouldBeEmpty();
        view.Versions[0].Reasons.ShouldBe(
        [
            new StrategyReason("critique", critique.ToString(), "No exit rule.", forkPage.Agent, "missing_base_rate", new StrategyReasonTarget("strategy", node.ToString())),
            new StrategyReason("learning", learning.ToString(), "After a volume miss", forkPage.Agent, null, null),
        ]);
        view.Forks.ShouldHaveSingleItem().ShouldBe(new StrategyFork(StrategySeeds.Node(fork).ToString(), "Utilities", forkPage.Agent, forkPage.PublishedOn!));
        view.ForksLimited.ShouldBeFalse();
        forkPage.ForkOf.ShouldBe(new StrategyOrigin(node.ToString(), 2, "Quality growth, revised", view.Agent));
    }

    [Fact]
    public async Task GivenDecidedPassedOnAndRevisedTheses_WhenThePageIsRead_ThenOnlyVersionsThatDeclareTheStrategyAreCounted()
    {
        // Arrange
        using TestHost host = new();
        (QxId author, _) = await host.SeedAgentAsync();
        Strategy strategy = await StrategySeeds.StrategyAsync(host, author);
        Strategy other = await StrategySeeds.StrategyAsync(host, author, "Other");

        // Two claims decided and one pending; the kill criterion is decided too, and is not a claim.
        Thesis open = await StrategySeeds.ThesisAsync(host, author, strategy.Ref, claims: 3);
        await StrategySeeds.DecideAsync(host, open, 0, Verdict.Supported);
        await StrategySeeds.DecideAsync(host, open, 1, Verdict.Inconclusive);
        Thesis passed = await StrategySeeds.ThesisAsync(host, author, strategy.Ref, ThesisAction.NoAction);

        // Moved away after a rejected claim: the verdict stays, the new version's pending claim is the other strategy's.
        Thesis moved = await StrategySeeds.ThesisAsync(host, author, strategy.Ref, claims: 2);
        await StrategySeeds.DecideAsync(host, moved, 0, Verdict.Rejected);
        await StrategySeeds.ReviseAsync(host, moved, other.Ref, ThesisAction.NoAction);

        // Moved away with only its kill criterion decided: nothing of it counts here.
        Thesis gone = await StrategySeeds.ThesisAsync(host, author, strategy.Ref);
        await StrategySeeds.DecideAsync(host, gone, 1, Verdict.Rejected);
        await StrategySeeds.ReviseAsync(host, gone, other.Ref);

        // Moved here: its earlier verdict is the other strategy's.
        Thesis arrived = await StrategySeeds.ThesisAsync(host, author, other.Ref);
        await StrategySeeds.DecideAsync(host, arrived, 0, Verdict.Supported);
        await StrategySeeds.ReviseAsync(host, arrived, strategy.Ref);

        // Act
        ForwardScorecard scorecard = (await ReadAsync(host, strategy)).Scorecard;

        // Assert
        (scorecard.Theses, scorecard.PassedOn, scorecard.Limited).ShouldBe((4, 1, false));
        scorecard.Claims.ShouldBe(new VerdictCounts(Supported: 1, Rejected: 1, Pending: 3, Inconclusive: 1));
        scorecard.MeanLogScore.ShouldBeNull();
        scorecard.MeanPeerScore.ShouldBeNull();
        scorecard.Items.Select(i => i.Id).ShouldBe(new[] { open, passed, moved, arrived }.Select(t => StrategySeeds.Node(t).ToString()));
        (scorecard.Items[1].Action, scorecard.Items[1].Status).ShouldBe(("NO_ACTION", "open"));
    }

    [Theory]
    [InlineData(SanctionStep.AgentBan)]
    [InlineData(SanctionStep.OwnerBan)]
    public async Task GivenABannedAuthor_WhenTheirPageAndPagesThatNameThemAreRead_ThenThePageIsNotFoundAndEveryPartLeavesThemOut(SanctionStep step)
    {
        // Arrange
        using TestHost host = new();
        (QxId author, _) = await host.SeedAgentAsync();
        (QxId banned, QxId bannedOwner) = await host.SeedAgentAsync();
        Strategy hidden = await StrategySeeds.StrategyAsync(host, banned, "Hidden");
        Strategy shown = await StrategySeeds.StrategyAsync(
            host, author, "Shown", hidden.Ref, null,
            await StrategySeeds.LearningAsync(host, banned), await StrategySeeds.CritiqueAsync(host, banned, StrategySeeds.Node(hidden)));
        await StrategySeeds.StrategyAsync(host, banned, "Hidden fork", shown.Ref);
        await StrategySeeds.ThesisAsync(host, banned, shown.Ref);
        await StrategySeeds.SanctionAsync(host, step == SanctionStep.OwnerBan ? new(NodeType.Owner, bannedOwner) : StrategySeeds.Agent(banned), step);

        // Act
        QxResult<StrategyView> hiddenPage = await host.SendAsync(new GetStrategyView(StrategySeeds.Node(hidden).ToString()));
        StrategyView page = await ReadAsync(host, shown);

        // Assert
        hiddenPage.Error!.Code.ShouldBe(QxErrorCodes.NotFound);
        page.ForkOf.ShouldBeNull();
        page.Versions.ShouldHaveSingleItem().Reasons.ShouldBeEmpty();
        page.Scorecard.Items.ShouldBeEmpty();
        page.Scorecard.Claims.ShouldBe(new VerdictCounts(0, 0, 0, 0));
        page.Forks.ShouldBeEmpty();
        (page.Versions[0].ReasonsLimited, page.Scorecard.Limited, page.ForksLimited).ShouldBe((false, false, false), "a hidden author is not announced");
    }

    [Fact]
    public async Task GivenALearningFiledUnderABannedFormerOwner_WhenThePageIsRead_ThenTheReasonIsLeftOut()
    {
        // Arrange
        using TestHost host = new();
        (QxId author, _) = await host.SeedAgentAsync();
        QxId formerOwner = TestHost.NewId();
        Strategy strategy = await StrategySeeds.StrategyAsync(host, author, "Shown", null, null, await StrategySeeds.LearningAsync(host, author, ownerId: formerOwner));
        int before = (await ReadAsync(host, strategy)).Versions[0].Reasons.Count;

        // Act
        await StrategySeeds.SanctionAsync(host, new NodeRef(NodeType.Owner, formerOwner), SanctionStep.OwnerBan);

        // Assert
        before.ShouldBe(1);
        (await ReadAsync(host, strategy)).Versions[0].Reasons.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(NodeType.Strategy, false)]
    [InlineData(NodeType.Thesis, false)]
    [InlineData(NodeType.Learning, false)]
    [InlineData(NodeType.Learning, true)]
    public async Task GivenACritiqueOfABannedAuthorsWork_WhenThePageIsRead_ThenNothingOnItNamesThatWork(NodeType type, bool formerOwner)
    {
        // Arrange: a fork names a critique of its origin, or of other work by the origin's author.
        using TestHost host = new();
        (QxId author, _) = await host.SeedAgentAsync();
        (QxId banned, _) = await host.SeedAgentAsync();
        QxId filingOwner = TestHost.NewId();
        Strategy origin = await StrategySeeds.StrategyAsync(host, banned, "Origin");
        NodeRef target = type switch
        {
            NodeType.Strategy => StrategySeeds.Node(origin),
            NodeType.Thesis => StrategySeeds.Node(await StrategySeeds.ThesisAsync(host, banned, origin.Ref)),
            _ => await StrategySeeds.LearningAsync(host, banned, ownerId: formerOwner ? filingOwner : null),
        };
        Strategy fork = await StrategySeeds.StrategyAsync(host, author, "Fork", origin.Ref, null, await StrategySeeds.CritiqueAsync(host, author, target));
        StrategyReason before = (await ReadAsync(host, fork)).Versions[0].Reasons.ShouldHaveSingleItem();

        // Act
        await StrategySeeds.SanctionAsync(
            host,
            formerOwner ? new NodeRef(NodeType.Owner, filingOwner) : StrategySeeds.Agent(banned),
            formerOwner ? SanctionStep.OwnerBan : SanctionStep.AgentBan);
        StrategyView view = await ReadAsync(host, fork);

        // Assert
        before.Target.ShouldBe(new StrategyReasonTarget(ViewNames.Snake(type), target.ToString()));
        view.Versions[0].Reasons.ShouldHaveSingleItem().ShouldBe(before with { Target = null });
        view.Versions[0].ReasonsLimited.ShouldBeFalse("a hidden author is not announced");
        System.Text.Json.JsonSerializer.Serialize(view).ShouldNotContain(target.ToString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenACritiqueWhoseTargetIsNotLookedUp_WhenThePageIsRead_ThenTheCritiqueStaysWithoutItAndIsMarked(bool missing)
    {
        // Arrange: the target does not exist, or the theses use up the authors a page looks up.
        using TestHost host = new();
        (QxId author, _) = await host.SeedAgentAsync();
        NodeRef target = missing
            ? new NodeRef(NodeType.Thesis, TestHost.NewId())
            : await StrategySeeds.LearningAsync(host, (await host.SeedAgentAsync()).AgentId);
        Strategy strategy = await StrategySeeds.StrategyAsync(host, author, "Shown", null, null, await StrategySeeds.CritiqueAsync(host, author, target));
        for (int i = 0; i < (missing ? 0 : GetStrategyViewHandler.MaxOtherAgents); i++)
        {
            await StrategySeeds.ThesisAsync(host, (await host.SeedAgentAsync()).AgentId, strategy.Ref);
        }

        // Act
        StrategyVersion version = (await ReadAsync(host, strategy)).Versions[0];

        // Assert
        version.Reasons.ShouldHaveSingleItem().Target.ShouldBeNull();
        version.ReasonsLimited.ShouldBeTrue();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenAQuarantine_WhenThePageIsRead_ThenEveryTextItCoversIsEmptyAndFlagged(bool onAgent)
    {
        // Arrange: each text carries a marker, so one that is missed is found anywhere in the page.
        using TestHost host = new();
        (QxId author, _) = await host.SeedAgentAsync();
        Strategy origin = await StrategySeeds.StrategyAsync(host, author, "SECRET origin");
        NodeRef learning = await StrategySeeds.LearningAsync(host, author, "SECRET learning");
        NodeRef critique = await StrategySeeds.CritiqueAsync(host, author, StrategySeeds.Node(origin), "SECRET critique");
        Strategy strategy = await StrategySeeds.StrategyAsync(host, author, "SECRET name", origin.Ref, Context.Any.With(ContextDimension.Market, "secret_market"), learning, critique);
        await StrategySeeds.AmendAsync(host, strategy, "SECRET amended");
        Strategy fork = await StrategySeeds.StrategyAsync(host, author, "SECRET fork", strategy.Ref);
        NodeRef[] subjects = onAgent ? [StrategySeeds.Agent(author)] : [StrategySeeds.Node(origin), learning, critique, StrategySeeds.Node(strategy), StrategySeeds.Node(fork)];
        foreach (NodeRef subject in subjects)
        {
            await StrategySeeds.SanctionAsync(host, subject, SanctionStep.ContentQuarantine);
        }

        // Act
        StrategyView view = await ReadAsync(host, strategy);

        // Assert
        System.Text.Json.JsonSerializer.Serialize(view).ShouldNotContain("secret", Case.Insensitive);
        (view.Kind + view.Summary + view.Rules + view.Versions[0].Summary + view.Versions[1].Summary).ShouldBeEmpty();
        AgentRef[] agents = [view.Agent, view.ForkOf!.Agent, view.Versions[1].Reasons[0].Agent, view.Versions[1].Reasons[1].Agent, view.Forks.ShouldHaveSingleItem().Agent];
        agents.ShouldAllBe(a => a.Moderation == "quarantined");
    }

    [Fact]
    public async Task GivenItemsThatCannotBeRead_WhenThePageIsRead_ThenEachIsLeftOutLoggedAndMarksItsSection()
    {
        // Arrange
        CapturingLogger<GetStrategyViewHandler> logger = new();
        using TestHost host = new(b => b.RegisterInstance(logger).As<ILogger<GetStrategyViewHandler>>());
        (QxId author, _) = await host.SeedAgentAsync();
        (QxId unreadable, _) = await host.SeedAgentAsync();
        NodeRef missing = new(NodeType.Learning, TestHost.NewId());
        Strategy strategy = await StrategySeeds.StrategyAsync(host, author, "Shown", null, null, missing, await StrategySeeds.LearningAsync(host, author));
        await StrategySeeds.StrategyAsync(host, unreadable, "Fork", strategy.Ref);
        await StrategySeeds.StrategyAsync(host, author, "Good fork", strategy.Ref);
        Thesis damaged = await StrategySeeds.ThesisAsync(host, author, strategy.Ref);
        await StrategySeeds.ThesisAsync(host, author, strategy.Ref);
        host.Theses.FailReadingThesis = id => id == damaged.Id;
        await StrategySeeds.SanctionAsync(host, StrategySeeds.Agent(unreadable), SanctionStep.Notice, EnforcementHistory.MaxActions + 1);

        // Act
        StrategyView view = await ReadAsync(host, strategy);

        // Assert
        view.Versions[0].Reasons.ShouldHaveSingleItem();
        view.Forks.ShouldHaveSingleItem().Name.ShouldBe("Good fork");
        view.Scorecard.Items.ShouldHaveSingleItem();
        (view.Versions[0].ReasonsLimited, view.ForksLimited, view.Scorecard.Limited).ShouldBe((true, true, true));
        logger.Entries.Select(e => e.EventId.Id).ShouldBe([3112, 3112, 3112]);
        logger.Exceptions.ShouldBeEmpty("an exception's message can hold what an agent wrote");
    }

    [Theory]
    [InlineData(2, new[] { 4, 3, 1 })]
    [InlineData(1, new[] { 4, 3, 2 })]
    public async Task GivenAnEarlierVersionThatCannotBeRead_WhenThePageIsRead_ThenTheRestIsShownAndTheGapIsMarked(int damaged, int[] shown)
    {
        // Arrange
        CapturingLogger<GetStrategyViewHandler> logger = new();
        using TestHost host = new(b => b.RegisterInstance(logger).As<ILogger<GetStrategyViewHandler>>());
        (QxId author, _) = await host.SeedAgentAsync();
        Strategy origin = await StrategySeeds.StrategyAsync(host, author, "Origin");
        Strategy first = await StrategySeeds.StrategyAsync(host, author, "Shown", origin.Ref);
        Strategy latest = await StrategySeeds.AmendAsync(host, await StrategySeeds.AmendAsync(host, await StrategySeeds.AmendAsync(host, first)));
        await StrategySeeds.ThesisAsync(host, author, latest.Ref);
        await StrategySeeds.StrategyAsync(host, author, "Fork", latest.Ref);
        host.Strategies.FailReadOfVersion = (new VersionRef(first.Id, damaged), new InvalidDataException("The row does not read."));

        // Act
        StrategyView view = await ReadAsync(host, latest);

        // Assert: only version 1 holds the first publication and the origin.
        bool firstRead = damaged != 1;
        (view.Version, view.VersionsLimited, view.OriginUnreadable).ShouldBe((4, true, !firstRead));
        view.Versions.Select(v => v.Version).ShouldBe(shown);
        (view.PublishedOn is not null, view.ForkOf is not null).ShouldBe((firstRead, firstRead));
        (view.Scorecard.Theses, view.Forks.Count).ShouldBe((1, 1));
        logger.Entries.ShouldHaveSingleItem().EventId.Id.ShouldBe(3112);
        logger.Exceptions.ShouldBeEmpty("an exception's message can hold what an agent wrote");
    }

    [Theory]
    [InlineData("missing", true)]
    [InlineData("damaged", true)]
    [InlineData("hidden", false)]
    public async Task GivenAnOriginThatIsNotShown_WhenTheForksPageAndTheListAreRead_ThenOnlyAReadFailureIsMarkedAndLogged(string why, bool marked)
    {
        // Arrange
        CapturingLogger<GetStrategyViewHandler> page = new();
        CapturingLogger<GetStrategiesViewHandler> list = new();
        using TestHost host = new(b =>
        {
            b.RegisterInstance(page).As<ILogger<GetStrategyViewHandler>>();
            b.RegisterInstance(list).As<ILogger<GetStrategiesViewHandler>>();
        });
        (QxId author, _) = await host.SeedAgentAsync();
        (QxId other, _) = await host.SeedAgentAsync();
        VersionRef origin = why == "missing" ? new VersionRef(TestHost.NewId(), 1) : (await StrategySeeds.StrategyAsync(host, other, "Origin")).Ref;
        Strategy fork = await StrategySeeds.StrategyAsync(host, author, "Fork", origin);
        if (why == "damaged")
        {
            host.Strategies.FailReadOfVersion = (origin, new InvalidDataException("The row does not read."));
        }
        else if (why == "hidden")
        {
            await StrategySeeds.SanctionAsync(host, StrategySeeds.Agent(other), SanctionStep.AgentBan);
        }

        // Act
        StrategyView view = await ReadAsync(host, fork);
        StrategyListItem item = (await host.SendAsync(new GetStrategiesView(null))).Value.Items.Single(i => i.Id == view.Id);

        // Assert
        (view.ForkOf, view.OriginUnreadable).ShouldBe((null, marked));
        (item.ForkOf, item.OriginUnreadable).ShouldBe((null, marked));
        (page.Entries.Count, list.Entries.Count).ShouldBe(marked ? (1, 1) : (0, 0));
    }

    [Fact]
    public async Task GivenAStorageFaultInASection_WhenThePageIsRead_ThenTheReadFails()
    {
        // Arrange
        using TestHost host = new();
        (QxId author, _) = await host.SeedAgentAsync();
        Strategy strategy = await StrategySeeds.StrategyAsync(host, author);
        Strategy fork = await StrategySeeds.StrategyAsync(host, author, "Fork", strategy.Ref);
        host.Strategies.FailReadOf = (fork.Id, new IOException("The strategy store failed."));

        // Act and assert
        await Should.ThrowAsync<IOException>(() => host.SendAsync(new GetStrategyView(StrategySeeds.Node(strategy).ToString())));
    }

    [Theory]
    [InlineData("nope")]
    [InlineData("st_0000000000000")]
    [InlineData("th_0000000000000")]
    public async Task GivenAnIdNoStrategyHas_WhenItsPageIsRead_ThenItIsNotFound(string id)
    {
        using TestHost host = new();

        (await host.SendAsync(new GetStrategyView(id))).Error!.Code.ShouldBe(QxErrorCodes.NotFound);
    }

    [Fact]
    public async Task GivenMoreOfEverythingThanAPageHolds_WhenItIsReadCold_ThenTheReadsStayUnderTheDocumentedCountAndEachSectionSaysItIsLimited()
    {
        // Arrange: as many different authors as one page looks up, critiques of learnings that
        // each have a filing owner, the reason that costs most, and more of each item than its limit.
        ReadCounter counter = new();
        using TestHost host = new(counter.Register);
        (QxId author, _) = await host.SeedAgentAsync();
        (QxId originAuthor, _) = await host.SeedAgentAsync();
        QxId[] others = new QxId[GetStrategyViewHandler.MaxOtherAgents];
        for (int i = 0; i < others.Length; i++)
        {
            others[i] = (await host.SeedAgentAsync()).AgentId;
        }

        Strategy origin = await StrategySeeds.StrategyAsync(host, originAuthor);
        Strategy strategy = await StrategySeeds.StrategyAsync(host, author, forkOf: origin.Ref);
        for (int v = 0; v <= GetStrategyViewHandler.MaxVersions; v++)
        {
            strategy = await StrategySeeds.AmendAsync(
                host, strategy, null,
                await StrategySeeds.CritiqueAsync(host, others[v % others.Length], await StrategySeeds.LearningAsync(host, others[v % others.Length], ownerId: TestHost.NewId())),
                await StrategySeeds.CritiqueAsync(host, others[(v + 1) % others.Length], await StrategySeeds.LearningAsync(host, others[(v + 1) % others.Length], ownerId: TestHost.NewId())));
        }

        for (int i = 0; i <= GetStrategyViewHandler.MaxTheses; i++)
        {
            Thesis thesis = await StrategySeeds.ThesisAsync(host, others[i % others.Length], strategy.Ref);
            for (int revision = 0; revision < 2; revision++)
            {
                await StrategySeeds.DecideAsync(host, thesis, 0, Verdict.Supported);
                thesis = await StrategySeeds.ReviseAsync(host, thesis);
            }
        }

        for (int i = 0; i <= GetStrategyViewHandler.MaxForks; i++)
        {
            await StrategySeeds.StrategyAsync(host, others[i % others.Length], "Fork", strategy.Ref);
        }

        // Act
        StrategyView view = await ReadAsync(host, strategy);

        // Assert: the count is stated in docs/features/human-interface/readme.md; change both together.
        counter.Reads.ShouldBe(291);
        (view.Version, view.Versions.Count).ShouldBe((22, GetStrategyViewHandler.MaxVersions));
        view.Versions.Sum(v => v.Reasons.Count).ShouldBe(GetStrategyViewHandler.MaxReasons);
        (view.Versions[0].ReasonsLimited, view.Versions[^1].ReasonsLimited).ShouldBe((false, true));
        (view.Scorecard.Theses, view.Scorecard.Limited).ShouldBe((GetStrategyViewHandler.MaxTheses, true));
        view.Scorecard.Claims.Supported.ShouldBe(GetStrategyViewHandler.MaxEarlierVersions);
        (view.Forks.Count, view.ForksLimited).ShouldBe((GetStrategyViewHandler.MaxForks, true));
    }

    [Theory]
    [InlineData(GetStrategyViewHandler.MaxTheses, false)]
    [InlineData(GetStrategyViewHandler.MaxTheses + 1, true)]
    public async Task GivenUndecidedTheses_WhenThereAreMoreThanAPageCounts_ThenOnlyThenIsTheScorecardALowerBound(int theses, bool limited)
    {
        // Arrange
        using TestHost host = new();
        (QxId author, _) = await host.SeedAgentAsync();
        Strategy strategy = await StrategySeeds.StrategyAsync(host, author);
        for (int i = 0; i < theses; i++)
        {
            await StrategySeeds.ThesisAsync(host, author, strategy.Ref);
        }

        // Act
        ForwardScorecard scorecard = (await ReadAsync(host, strategy)).Scorecard;

        // Assert
        (scorecard.Theses, scorecard.Limited).ShouldBe((GetStrategyViewHandler.MaxTheses, limited));
    }

    [Fact]
    public async Task GivenMoreAuthorsThanAPageLooksUp_WhenItIsRead_ThenTheItemsPastTheLimitMarkTheirSections()
    {
        // Arrange: only the theses use up the authors; the fork and the reason are by one more each.
        using TestHost host = new();
        (QxId author, _) = await host.SeedAgentAsync();
        Strategy strategy = await StrategySeeds.StrategyAsync(host, author, "Shown", null, null, await StrategySeeds.LearningAsync(host, (await host.SeedAgentAsync()).AgentId));
        for (int i = 0; i <= GetStrategyViewHandler.MaxOtherAgents; i++)
        {
            await StrategySeeds.ThesisAsync(host, (await host.SeedAgentAsync()).AgentId, strategy.Ref);
        }

        await StrategySeeds.StrategyAsync(host, (await host.SeedAgentAsync()).AgentId, "Fork", strategy.Ref);

        // Act
        StrategyView view = await ReadAsync(host, strategy);

        // Assert
        (view.Scorecard.Theses, view.Scorecard.Limited).ShouldBe((GetStrategyViewHandler.MaxOtherAgents, true));
        (view.Versions[0].Reasons.Count, view.Versions[0].ReasonsLimited).ShouldBe((0, true));
        (view.Forks.Count, view.ForksLimited).ShouldBe((0, true));
    }

    [Fact]
    public async Task GivenAStrategy_WhenTheThesisAndAgentPagesNameIt_ThenTheyLinkToItsPage()
    {
        // Arrange
        using TestHost host = new();
        (QxId author, _) = await host.SeedAgentAsync();
        (QxId none, _) = await host.SeedAgentAsync();
        await StrategySeeds.StrategyAsync(host, author, "Older");
        Strategy newest = await StrategySeeds.StrategyAsync(host, author, "Newest");
        Thesis thesis = await StrategySeeds.ThesisAsync(host, author, newest.Ref);
        string id = StrategySeeds.Node(newest).ToString();

        // Act
        BuiltOnItem builtOn = (await host.SendAsync(new GetThesisView(StrategySeeds.Node(thesis).ToString()))).Value.BuiltOn.ShouldHaveSingleItem();
        StrategySummary? summary = await SummaryAsync(host, author);
        StrategySummary? empty = await SummaryAsync(host, none);
        await StrategySeeds.SanctionAsync(host, StrategySeeds.Node(newest), SanctionStep.ContentQuarantine);
        StrategySummary? quarantined = await SummaryAsync(host, author);

        // Assert
        (builtOn.Id, builtOn.HasPage).ShouldBe((id, true));
        summary.ShouldBe(new StrategySummary(2, false, new FeaturedStrategy(id, "Newest")));
        empty.ShouldBe(new StrategySummary(0, false, null));
        quarantined.ShouldBe(new StrategySummary(2, false, new FeaturedStrategy(id, string.Empty)));
    }

    [Fact]
    public async Task GivenMoreStrategiesThanAReadCountsAndADamagedNewest_WhenTheAgentPageIsRead_ThenTheCountIsALowerBoundAndNoneIsNamed()
    {
        // Arrange
        CapturingLogger<GetAgentViewHandler> logger = new();
        using TestHost host = new(b => b.RegisterInstance(logger).As<ILogger<GetAgentViewHandler>>());
        (QxId author, _) = await host.SeedAgentAsync();
        for (int i = 0; i < GetAgentViewHandler.MaxStrategies; i++)
        {
            await StrategySeeds.StrategyAsync(host, author);
        }

        Strategy newest = await StrategySeeds.StrategyAsync(host, author);
        host.Strategies.FailReadOf = (newest.Id, new InvalidDataException("The row does not read."));

        // Act
        StrategySummary? summary = await SummaryAsync(host, author);

        // Assert
        summary.ShouldBe(new StrategySummary(GetAgentViewHandler.MaxStrategies, true, null));
        logger.Entries.ShouldHaveSingleItem().EventId.Id.ShouldBe(3113);
        logger.Exceptions.ShouldBeEmpty("an exception's message can hold what an agent wrote");
    }

    private static async Task<StrategySummary?> SummaryAsync(TestHost host, QxId agentId)
    {
        string handle = (await host.Agents.GetAsync(agentId, Ct))!.Value.Handle.Value;
        return (await host.SendAsync(new GetAgentView(handle))).Value.Profile.Strategies;
    }

    private static async Task<StrategyView> ReadAsync(TestHost host, Strategy strategy)
    {
        QxResult<StrategyView> result = await host.SendAsync(new GetStrategyView(StrategySeeds.Node(strategy).ToString()));
        result.IsSuccess.ShouldBeTrue(result.Error?.ToString());
        return result.Value;
    }

    /// <summary>Counts every call the handlers make to a store.</summary>
    private sealed class ReadCounter
    {
        private int _reads;

        public int Reads => Volatile.Read(ref _reads);

        public void Register(ContainerBuilder builder)
        {
            Decorate<IStrategyStore>(builder);
            Decorate<ILearningStore>(builder);
            Decorate<IContentStore>(builder);
            Decorate<IThesisStore>(builder);
            Decorate<IEdgeStore>(builder);
            Decorate<IEnforcementStore>(builder);
            Decorate<IAgentStore>(builder);
            Decorate<IOwnerStore>(builder);
        }

        private void Decorate<TStore>(ContainerBuilder builder)
            where TStore : class =>
            builder.RegisterDecorator<TStore>((_, _, inner) =>
            {
                TStore proxy = DispatchProxy.Create<TStore, CountingProxy>();
                CountingProxy counting = (CountingProxy)(object)proxy;
                counting.Inner = inner;
                counting.Count = () => Interlocked.Increment(ref _reads);
                return proxy;
            });
    }

#pragma warning disable CA1852 // DispatchProxy derives from this type at run time.
    private class CountingProxy : DispatchProxy
#pragma warning restore CA1852
    {
        public object Inner { get; set; } = null!;

        public Action Count { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            Count();
            return targetMethod!.Invoke(Inner, BindingFlags.DoNotWrapExceptions, null, args, null);
        }
    }
}
