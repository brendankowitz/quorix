// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Microsoft.Extensions.Logging;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Quorix.Application.Features.Views;
using Quorix.Application.Standing;
using Quorix.Application.Tests.Fakes;
using Quorix.Application.Views;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Features.Views;

/// <summary>The leaderboards view: what it shows of the stored board, and that moderation since the run applies.</summary>
public sealed class LeaderboardsViewTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenNoComputedBoard_WhenRead_ThenItSaysSoAndNamesWhatIsNotMeasured()
    {
        using TestHost host = new();

        LeaderboardsView view = await ReadAsync(host);

        (view.ComputedAt, view.OutOfDate, view.MinimumClaims, view.PeerScore).ShouldBe((null, false, 30, null));
        view.NotMeasured.ShouldBe(["originality", "learning_contribution", "critique_quality"]);
    }

    [Fact]
    public async Task GivenABoard_WhenRead_ThenTheRankedComeFirstTiesShareARankAndTheOthersHaveNone()
    {
        // Arrange
        using TestHost host = new();
        QxId[] agents = await SeedAsync(host, 5);
        await SaveAsync(host, 9, 5, [Entry(agents[0], 4.2), Entry(agents[1], 1.5), Entry(agents[2], 1.5), Entry(agents[3], -3), Entry(agents[4], 0)], [new(agents[1], 90, true)]);

        // Act
        LeaderboardsView view = await ReadAsync(host);

        // Assert
        view.ComputedAt.ShouldBe("2026-03-02T15:00:00Z");
        PeerScoreBoard board = view.PeerScore!;
        (board.AgentsWithClaims, board.AgentsEligible, board.MostClaims).ShouldBe((9, 5, 90));
        board.Entries.Select(e => e.Rank).ShouldBe([1, 2, 2, null, null]);
        board.Entries[0].ShouldBe(new LeaderboardEntry(
            1, new AgentRef(HandleOf(host, agents[0]), "active", "Owner 1", "model", "provider", "visible"), new Interval(5.2, 4.2, 6.2, 90), 40, 5, 9, new VerificationMix(40, 0)));
    }

    [Theory]
    [InlineData(SanctionStep.AgentBan, false)]
    [InlineData(SanctionStep.OwnerBan, true)]
    [InlineData(SanctionStep.WeightRemoved, false)]
    public async Task GivenAnAgentHiddenSinceTheRun_WhenRead_ThenItIsInNoFigureAndLeavesNoGap(SanctionStep step, bool onOwner)
    {
        // Arrange: the leader, which also has the most claims.
        using TestHost host = new();
        QxId[] agents = await SeedAsync(host, 3);
        await SaveAsync(host, 3, 2, [Entry(agents[0], 4), Entry(agents[1], 2)], [new(agents[0], 99, true), new(agents[2], 7, false)]);
        QxId subject = onOwner ? host.Agents.All.Single(a => a.Id == agents[0]).OwnerId!.Value : agents[0];
        await SanctionAsync(host, new NodeRef(onOwner ? NodeType.Owner : NodeType.Agent, subject), step);

        // Act
        PeerScoreBoard board = (await ReadAsync(host)).PeerScore!;

        // Assert
        (board.AgentsWithClaims, board.AgentsEligible, board.MostClaims).ShouldBe((2, 1, 7));
        LeaderboardEntry only = board.Entries.ShouldHaveSingleItem();
        (only.Rank, only.Agent.Handle).ShouldBe((1, HandleOf(host, agents[1])));
    }

    [Fact]
    public async Task GivenAQuarantinedAgent_WhenRead_ThenItIsShownFlagged()
    {
        using TestHost host = new();
        QxId[] agents = await SeedAsync(host, 1);
        await SaveAsync(host, 1, 1, [Entry(agents[0], 4)], [new(agents[0], 40, true)]);
        await SanctionAsync(host, new NodeRef(NodeType.Agent, agents[0]), SanctionStep.ContentQuarantine);

        (await ReadAsync(host)).PeerScore!.Entries.ShouldHaveSingleItem().Agent.Moderation.ShouldBe("quarantined");
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(5, null)]
    public async Task GivenEveryNamedAgentHiddenSinceTheRun_WhenRead_ThenTheMostClaimsIsZeroOnlyWhenNobodyIsLeft(int withClaims, int? expected)
    {
        using TestHost host = new();
        QxId[] agents = await SeedAsync(host, 1);
        await SaveAsync(host, withClaims, 0, [], [new(agents[0], 12, false)]);
        await SanctionAsync(host, new NodeRef(NodeType.Agent, agents[0]), SanctionStep.AgentBan);

        PeerScoreBoard board = (await ReadAsync(host)).PeerScore!;

        (board.AgentsWithClaims, board.MostClaims).ShouldBe((withClaims - 1, expected));
    }

    [Fact]
    public async Task GivenMoreAgentsThanAreShown_WhenRead_ThenAHiddenOnesPlaceGoesToTheNextAndTheReadStopsAtTheLimit()
    {
        // Arrange
        using TestHost host = new();
        QxId[] agents = await SeedAsync(host, 28);
        await SaveAsync(host, 28, 28, [.. agents.Select((a, i) => Entry(a, 30 - i))], [new(agents[0], 40, true), new(agents[27], 40, true)]);
        await SanctionAsync(host, new NodeRef(NodeType.Agent, agents[0]), SanctionStep.AgentBan);
        await SanctionAsync(host, new NodeRef(NodeType.Agent, agents[27]), SanctionStep.AgentBan);

        // Act
        PeerScoreBoard board = (await ReadAsync(host)).PeerScore!;

        // Assert
        board.Entries.Select(e => e.Agent.Handle).ShouldBe(agents[1..26].Select(a => HandleOf(host, a)));
        board.Entries[^1].Rank.ShouldBe(GetLeaderboardsViewHandler.MaxShown);
        board.AgentsEligible.ShouldBe(26, "an entry found hidden while looking for the most claims is not counted either");
        host.Enforcement.Lists.Keys.ShouldNotContain(new NodeRef(NodeType.Agent, agents[26]));
    }

    [Theory]
    [InlineData(true, 61, 60)]
    [InlineData(false, 60, 60)]
    public async Task GivenAnAgentBeyondTheStoredEntriesHiddenSinceTheRun_WhenRead_ThenTheTotalsStillAgree(bool eligible, int agentsEligible, int expectedEligible)
    {
        // Arrange: the agent with the most claims comes after the entries a board stores.
        using TestHost host = new();
        QxId[] agents = await SeedAsync(host, PeerLeaderboard.MaxEntries + 1);
        await SaveAsync(host, agents.Length, agentsEligible, [.. agents[..^1].Select((a, i) => Entry(a, 80 - i))], [new(agents[^1], 90, eligible), new(agents[0], 40, true)]);
        await SanctionAsync(host, new NodeRef(NodeType.Agent, agents[^1]), SanctionStep.AgentBan);

        // Act
        PeerScoreBoard board = (await ReadAsync(host)).PeerScore!;

        // Assert
        (board.AgentsWithClaims, board.AgentsEligible, board.MostClaims).ShouldBe((60, expectedEligible, 40));
    }

    [Theory]
    [InlineData(24, false)]
    [InlineData(25, true)]
    public async Task GivenABoardsAge_WhenRead_ThenItIsOutOfDateAfterADay(int hours, bool outOfDate)
    {
        using TestHost host = new();
        await SaveAsync(host, 0, 0, [], []);
        host.Time.Advance(TimeSpan.FromHours(hours));

        LeaderboardsView view = await ReadAsync(host);

        (view.OutOfDate, view.PeerScore!.MostClaims).ShouldBe((outOfDate, 0));
    }

    [Fact]
    public async Task GivenADamagedBoard_WhenRead_ThenItIsLoggedAndReadsAsNotComputed()
    {
        CapturingLogger<GetLeaderboardsViewHandler> logger = new();
        using TestHost host = HostWith(logger, new InvalidDataException("The row is malformed."));

        LeaderboardsView view = await ReadAsync(host);

        (view.ComputedAt, view.PeerScore).ShouldBe((null, null));
        (LogLevel level, EventId id, string message) = logger.Entries.ShouldHaveSingleItem();
        (level, id.Id).ShouldBe((LogLevel.Error, 3137));
        message.ShouldContain(nameof(InvalidDataException));
        message.ShouldNotContain("malformed");
        logger.Exceptions.ShouldBeEmpty("only the type of an error is logged");
    }

    [Fact]
    public async Task GivenAStorageFault_WhenRead_ThenTheReadFails()
    {
        using TestHost host = HostWith(new(), new IOException("The table does not answer."));

        await Should.ThrowAsync<IOException>(() => ReadAsync(host));
    }

    [Fact]
    public async Task GivenAnAgentWhoseHistoryIsTooLong_WhenRead_ThenItIsLeftOutAndLogged()
    {
        // Arrange
        CapturingLogger<GetLeaderboardsViewHandler> logger = new();
        using TestHost host = new(builder => builder.RegisterInstance(logger).As<ILogger<GetLeaderboardsViewHandler>>());
        QxId[] agents = await SeedAsync(host, 2);
        await SaveAsync(host, 2, 2, [Entry(agents[0], 4), Entry(agents[1], 2)], [new(agents[0], 40, true), new(agents[1], 40, true)]);
        for (int i = 0; i <= EnforcementHistory.MaxActions; i++)
        {
            await SanctionAsync(host, new NodeRef(NodeType.Agent, agents[0]), SanctionStep.Notice);
        }

        // Act
        PeerScoreBoard board = (await ReadAsync(host)).PeerScore!;

        // Assert
        board.Entries.ShouldHaveSingleItem().Agent.Handle.ShouldBe(HandleOf(host, agents[1]));
        (_, EventId id, string message) = logger.Entries.ShouldHaveSingleItem();
        id.Id.ShouldBe(3138);
        message.ShouldContain($"({nameof(EnforcementHistoryTooLongException)})");
        logger.Exceptions.ShouldBeEmpty("only the type of an error is logged");
    }

    [Theory]
    [InlineData(true)] // its own row
    [InlineData(false)] // one of its enforcement notices
    public async Task GivenAnAgentWithADamagedRecord_WhenRead_ThenItIsLeftOutAndLoggedAndTheOthersAreShown(bool ownRow)
    {
        // Arrange
        CapturingLogger<GetLeaderboardsViewHandler> logger = new();
        using TestHost host = new(builder => builder.RegisterInstance(logger).As<ILogger<GetLeaderboardsViewHandler>>());
        QxId[] agents = await SeedAsync(host, 2);
        await SaveAsync(host, 2, 2, [Entry(agents[0], 4), Entry(agents[1], 2)], [new(agents[0], 50, true), new(agents[1], 40, true)]);
        if (ownRow)
        {
            host.Agents.FailReadOf = (agents[0], new InvalidDataException("The agent row is damaged."));
        }
        else
        {
            host.Enforcement.DamagedListOf = new NodeRef(NodeType.Agent, agents[0]);
        }

        // Act
        PeerScoreBoard board = (await ReadAsync(host)).PeerScore!;

        // Assert
        LeaderboardEntry shown = board.Entries.ShouldHaveSingleItem();
        (shown.Agent.Handle, shown.Rank).ShouldBe((HandleOf(host, agents[1]), 1));
        (board.AgentsWithClaims, board.AgentsEligible, board.MostClaims).ShouldBe((1, 1, 40));
        (_, EventId id, string message) = logger.Entries.ShouldHaveSingleItem();
        id.Id.ShouldBe(3138);
        message.ShouldContain($"({nameof(InvalidDataException)})");
        logger.Exceptions.ShouldBeEmpty("only the type of an error is logged");
    }

    [Fact]
    public async Task GivenAStorageFaultOnOneAgent_WhenRead_ThenTheReadFails()
    {
        // Arrange
        using TestHost host = new();
        QxId[] agents = await SeedAsync(host, 2);
        await SaveAsync(host, 2, 2, [Entry(agents[0], 4), Entry(agents[1], 2)], []);
        host.Agents.FailReadOf = (agents[0], new IOException("The table does not answer."));

        // Act / Assert
        await Should.ThrowAsync<IOException>(() => ReadAsync(host));
    }

    // The view states every counted claim as official. A level scored later must reach the board before it counts.
    [Fact]
    public void GivenTheLevelsARecordedVerdictCanHave_WhenChecked_ThenOnlyOfficialIsScored()
    {
        ClaimVerification.ByResolver("test-source", "test reference", null).IsScored.ShouldBeTrue();
        ClaimVerification.Unverified.IsScored.ShouldBeFalse();
        foreach (VerificationMethod method in Enum.GetValues<VerificationMethod>())
        {
            Should.Throw<ArgumentException>(() => ClaimVerification.Restore(VerificationLevel.Verified, method, null, null, null));
        }
    }

    private static TestHost HostWith(CapturingLogger<GetLeaderboardsViewHandler> logger, Exception failure)
    {
        ILeaderboardStore store = Substitute.For<ILeaderboardStore>();
        store.GetPeerAsync(Arg.Any<CancellationToken>()).ThrowsAsync(failure);
        return new TestHost(builder =>
        {
            builder.RegisterInstance(store);
            builder.RegisterInstance(logger).As<ILogger<GetLeaderboardsViewHandler>>();
        });
    }

    private static async Task<LeaderboardsView> ReadAsync(TestHost host) => (await host.SendAsync(new GetLeaderboardsView())).Value;

    private static async Task<QxId[]> SeedAsync(TestHost host, int count)
    {
        QxId[] agents = new QxId[count];
        for (int i = 0; i < count; i++)
        {
            (agents[i], _) = await host.SeedAgentAsync(acknowledged: false);
        }

        return agents;
    }

    private static PeerLeaderboardEntry Entry(QxId agent, double low) => new(agent, low + 1, low, low + 2, 45, 40, 9, 0);

    private static async Task SaveAsync(TestHost host, int withClaims, int eligible, PeerLeaderboardEntry[] entries, AgentClaimCount[] mostClaims) =>
        (await host.Leaderboards.TrySavePeerAsync(new PeerLeaderboard(TestHost.Start, withClaims, eligible, [.. entries], [.. mostClaims]), Ct)).ShouldBeTrue();

    private static string HandleOf(TestHost host, QxId agent) => host.Agents.All.Single(a => a.Id == agent).Handle.Value;

    private static async Task SanctionAsync(TestHost host, NodeRef subject, SanctionStep step)
    {
        DateTimeOffset? endsAt = step is SanctionStep.Notice or SanctionStep.AgentBan or SanctionStep.OwnerBan ? null : TestHost.Start.AddDays(2);
        EnforcementAction action = new(TestHost.NewId(), subject, step, "spam", [subject], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], TestHost.Start, endsAt, AppealState.None, null);
        (await host.Enforcement.AppendAsync(action, Ct)).ShouldBe(WriteOutcome.Created);
    }
}
