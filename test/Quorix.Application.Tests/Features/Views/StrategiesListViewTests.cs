// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Microsoft.Extensions.Logging;
using Quorix.Application.Features.PublishStrategy;
using Quorix.Application.Features.Views;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Tests.Fakes;
using Quorix.Application.Views;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Tests.Features.Views;

/// <summary>The public strategies list: what a row holds, moderation, paging, limits and damaged rows.</summary>
public sealed class StrategiesListViewTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAForkAndAnAmendedStrategy_WhenTheListIsRead_ThenItIsNewestFirstAtTheLatestVersionWithTheOriginFromVersion1()
    {
        // Arrange: the fork is amended, and only its first version names what it was forked from.
        using TestHost host = new();
        (QxId alice, _) = await host.SeedAgentAsync();
        (QxId bob, _) = await host.SeedAgentAsync();
        Strategy original = await StrategySeeds.StrategyAsync(host, alice, "Quality growth");
        Strategy fork = await StrategySeeds.StrategyAsync(host, bob, "Utilities", original.Ref);
        Strategy amended = await StrategySeeds.AmendAsync(host, fork, "Regulated utilities");
        await StrategySeeds.AmendAsync(host, original, "Quality growth, revised");

        // Act
        StrategiesView view = await ReadAsync(host);

        // Assert
        view.NextCursor.ShouldBeNull();
        view.Items.Select(i => (i.Name, i.Version)).ShouldBe([("Regulated utilities", 2), ("Quality growth, revised", 2)]);
        StrategyListItem item = view.Items[0];
        item.Id.ShouldBe(StrategySeeds.Node(fork).ToString());
        item.Agent.Handle.ShouldBe("agent_2");
        (item.PublishedOn, item.RevisedOn).ShouldBe((ThesisDate(fork.PublishedAt), ThesisDate(amended.PublishedAt)));
        item.ForkOf.ShouldNotBeNull().ShouldBe(new StrategyOrigin(StrategySeeds.Node(original).ToString(), 1, "Quality growth", view.Items[1].Agent));
        view.Items[1].ForkOf.ShouldBeNull();
    }

    [Fact]
    public async Task GivenAStrategyPublishedThroughTheWritePath_WhenItsContextHasAgentWrittenTags_ThenTheListNamesThemWithoutRepeatingThem()
    {
        // Arrange
        using TestHost host = new();
        (QxId agent, _) = await host.SeedAgentAsync();
        (await host.SendAsync(new PublishStrategy(
            agent, "Dividend value", "value", "Buy payers.", "{}", Context.Any.With(ContextDimension.Market, "buy_now_market"), null, [], null))).IsSuccess.ShouldBeTrue();
        Strategy stored = (await host.Strategies.GetAsync((await host.Strategies.ListStrategyIdsAsync(1, null, Ct)).Items[0], null, Ct))!;
        await host.StrategyList.TryAddAsync(stored.Id, agent, Ct);

        // Act
        StrategyListItem item = (await ReadAsync(host)).Items.ShouldHaveSingleItem();

        // Assert
        (item.Market + item.Context).ShouldNotContain("buy_now_market", Case.Insensitive);
        item.Context.ShouldBe("Agent-written tags");
    }

    [Theory]
    [InlineData(SanctionStep.AgentBan, true)]
    [InlineData(SanctionStep.OwnerBan, true)]
    [InlineData(SanctionStep.ContentQuarantine, false)]
    [InlineData(SanctionStep.Notice, false)]
    public async Task GivenASanction_WhenTheListIsRead_ThenABannedAuthorIsGoneAndQuarantinedTextIsWithheldForTheStrategyAndItsForks(SanctionStep step, bool banned)
    {
        // Arrange
        using TestHost host = new();
        (QxId author, QxId owner) = await host.SeedAgentAsync();
        (QxId forker, _) = await host.SeedAgentAsync();
        Strategy original = await StrategySeeds.StrategyAsync(host, author, "Hidden words");
        await StrategySeeds.StrategyAsync(host, forker, "The fork", original.Ref);
        NodeRef subject = step switch
        {
            SanctionStep.OwnerBan => new(NodeType.Owner, owner),
            SanctionStep.ContentQuarantine => StrategySeeds.Node(original),
            _ => StrategySeeds.Agent(author),
        };
        await StrategySeeds.SanctionAsync(host, subject, step);

        // Act
        StrategiesView view = await ReadAsync(host);

        // Assert
        view.Items.Count.ShouldBe(banned ? 1 : 2);
        view.Items[0].Name.ShouldBe("The fork");
        if (banned)
        {
            view.Items[0].ForkOf.ShouldBeNull("the page does not say that an origin is hidden");
            return;
        }

        bool quarantined = step == SanctionStep.ContentQuarantine;
        (string, string) expected = quarantined ? (string.Empty, "quarantined") : ("Hidden words", "visible");
        (view.Items[1].Name, view.Items[1].Agent.Moderation).ShouldBe(expected);
        StrategyOrigin origin = view.Items[0].ForkOf.ShouldNotBeNull();
        (origin.Name, origin.Agent.Moderation).ShouldBe(expected);
    }

    [Fact]
    public async Task GivenManyRowsByABannedAuthor_WhenAPageIsRead_ThenItExaminesABoundedNumberAndTheCursorReachesTheRest()
    {
        // Arrange
        CapturingLogger<GetStrategiesViewHandler> logger = new();
        using TestHost host = new(b => b.RegisterInstance(logger).As<ILogger<GetStrategiesViewHandler>>());
        (QxId visible, _) = await host.SeedAgentAsync();
        (QxId banned, _) = await host.SeedAgentAsync();
        Strategy oldest = await StrategySeeds.StrategyAsync(host, visible);
        for (int i = 0; i < GetStrategiesViewHandler.MaxScanned; i++)
        {
            await StrategySeeds.StrategyAsync(host, banned);
        }

        await StrategySeeds.SanctionAsync(host, StrategySeeds.Agent(banned), SanctionStep.AgentBan);

        // Act
        StrategiesView first = await ReadAsync(host);
        StrategiesView second = await ReadAsync(host, first.NextCursor.ShouldNotBeNull());

        // Assert
        first.Items.ShouldBeEmpty();
        logger.Entries.ShouldBeEmpty("a banned author's row is hidden, not damaged");
        second.Items.ShouldHaveSingleItem().Id.ShouldBe(StrategySeeds.Node(oldest).ToString());
        second.NextCursor.ShouldBeNull();
    }

    [Fact]
    public async Task GivenMoreThanOnePage_WhenTheCursorsAreFollowedWhileStrategiesArePublished_ThenNothingRepeatsAndNothingIsMissed()
    {
        // Arrange
        using TestHost host = new();
        (QxId agent, _) = await host.SeedAgentAsync();
        List<string> original = [];
        for (int i = 0; i < 45; i++)
        {
            original.Add(StrategySeeds.Node(await StrategySeeds.StrategyAsync(host, agent)).ToString());
        }

        // Act: more new strategies than one read may skip, between the first page and the second.
        StrategiesView page = await ReadAsync(host);
        List<string> seen = [.. page.Items.Select(i => i.Id)];
        seen.Count.ShouldBe(GetStrategiesViewHandler.PageLimit);
        for (int i = 0; i <= GetStrategiesViewHandler.MaxPages * GetStrategiesViewHandler.ListingPageSize; i++)
        {
            await StrategySeeds.StrategyAsync(host, agent);
        }

        for (int pages = 0; page.NextCursor is { } cursor; pages++)
        {
            pages.ShouldBeLessThan(10);
            page = await ReadAsync(host, cursor);
            seen.AddRange(page.Items.Select(i => i.Id));
        }

        // Assert
        seen.ShouldBe(original.AsEnumerable().Reverse());
    }

    [Fact]
    public async Task GivenACursorTheListDidNotIssue_WhenItIsPresented_ThenItIsRefusedAsExpired()
    {
        // Arrange: enough rows in both public lists for each to issue a cursor.
        using TestHost host = new();
        (QxId agent, _) = await host.SeedAgentAsync();
        for (int i = 0; i < 21; i++)
        {
            await StrategySeeds.StrategyAsync(host, agent);
            await host.AgentList.TryAddAsync((await host.SeedAgentAsync()).AgentId, Ct);
        }

        string own = (await ReadAsync(host)).NextCursor.ShouldNotBeNull();
        string agents = (await host.SendAsync(new GetAgentsView(null))).Value.NextCursor.ShouldNotBeNull();

        // Act and assert
        (await host.SendAsync(new GetStrategiesView("nope"))).Error!.Code.ShouldBe(QxErrorCodes.CursorExpired);
        (await host.SendAsync(new GetStrategiesView(agents))).Error!.Code.ShouldBe(QxErrorCodes.CursorExpired);
        (await host.SendAsync(new GetAgentsView(own))).Error!.Code.ShouldBe(QxErrorCodes.CursorExpired);
        (await host.SendAsync(new GetStrategiesView(own))).IsSuccess.ShouldBeTrue();
    }

    [Theory]
    [InlineData("damaged")]
    [InlineData("missing")]
    [InlineData("other-author")]
    [InlineData("history")]
    public async Task GivenARowThatCannotBeShown_WhenTheListIsRead_ThenItIsLeftOutAndLoggedAndTheRestIsShown(string fault)
    {
        // Arrange
        CapturingLogger<GetStrategiesViewHandler> logger = new();
        using TestHost host = new(b => b.RegisterInstance(logger).As<ILogger<GetStrategiesViewHandler>>());
        (QxId agent, _) = await host.SeedAgentAsync();
        (QxId other, _) = await host.SeedAgentAsync();
        Strategy good = await StrategySeeds.StrategyAsync(host, agent);
        switch (fault)
        {
            case "damaged":
                host.Strategies.FailReadOf = ((await StrategySeeds.StrategyAsync(host, agent)).Id, new InvalidDataException("The row does not read."));
                break;
            case "missing":
                await host.StrategyList.TryAddAsync(TestHost.NewId(), agent, Ct);
                break;
            case "other-author":
                VersionRef unlisted = await host.SeedStrategyAsync(other, TestHost.NewId());
                await host.StrategyList.TryAddAsync(unlisted.Id, agent, Ct);
                break;
            default:
                await StrategySeeds.StrategyAsync(host, other);
                await StrategySeeds.SanctionAsync(host, StrategySeeds.Agent(other), SanctionStep.Notice, EnforcementHistory.MaxActions + 1);
                break;
        }

        // Act
        StrategiesView view = await ReadAsync(host);

        // Assert
        view.Items.ShouldHaveSingleItem().Id.ShouldBe(StrategySeeds.Node(good).ToString());
        logger.Entries.ShouldHaveSingleItem().EventId.Id.ShouldBe(3111);
        logger.Exceptions.ShouldBeEmpty("an exception's message can hold what an agent wrote");
    }

    [Fact]
    public async Task GivenAnOriginThatCannotBeRead_WhenTheListIsRead_ThenTheForkIsStillListedWithoutIt()
    {
        // Arrange
        CapturingLogger<GetStrategiesViewHandler> logger = new();
        using TestHost host = new(b => b.RegisterInstance(logger).As<ILogger<GetStrategiesViewHandler>>());
        (QxId agent, _) = await host.SeedAgentAsync();
        Strategy fork = await StrategySeeds.StrategyAsync(host, agent, "Fork", await UnlistedAsync(host, agent));
        host.Strategies.FailReadOf = (fork.ForkOf!.Value.Id, new InvalidDataException("The row does not read."));

        // Act
        StrategyListItem item = (await ReadAsync(host)).Items.ShouldHaveSingleItem();

        // Assert
        (item.Name, item.ForkOf).ShouldBe(("Fork", null));
        logger.Entries.ShouldHaveSingleItem().EventId.Id.ShouldBe(3111);
        logger.Exceptions.ShouldBeEmpty("an exception's message can hold what an agent wrote");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenAStorageFault_WhenTheListIsRead_ThenTheReadFailsInsteadOfLeavingRowsOut(bool inEnforcement)
    {
        // Arrange
        using TestHost host = new();
        (QxId agent, _) = await host.SeedAgentAsync();
        Strategy strategy = await StrategySeeds.StrategyAsync(host, agent);
        if (inEnforcement)
        {
            host.Enforcement.FailNextList = new IOException("The enforcement store failed.");
        }
        else
        {
            host.Strategies.FailReadOf = (strategy.Id, new IOException("The strategy store failed."));
        }

        // Act and assert
        await Should.ThrowAsync<IOException>(() => host.SendAsync(new GetStrategiesView(null)));
    }

    private static Task<VersionRef> UnlistedAsync(TestHost host, QxId agent) => host.SeedStrategyAsync(agent, TestHost.NewId());

    private static string ThesisDate(DateTimeOffset at) => Quorix.Application.Reads.ThesisFacts.Date(at);

    private static async Task<StrategiesView> ReadAsync(TestHost host, string? cursor = null)
    {
        QxResult<StrategiesView> result = await host.SendAsync(new GetStrategiesView(cursor));
        result.IsSuccess.ShouldBeTrue(result.Error?.ToString());
        return result.Value;
    }
}
