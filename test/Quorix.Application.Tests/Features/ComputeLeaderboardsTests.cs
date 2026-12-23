// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Autofac;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Quorix.Application.Configuration;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Markets;
using Quorix.Application.Resolutions;
using Quorix.Application.Results;
using Quorix.Application.Tests.Fakes;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.Application.Tests.Features;

/// <summary>The leaderboards job: what counts, who is left out, and that a run which cannot be whole saves nothing.</summary>
public sealed class ComputeLeaderboardsTests
{
    private static readonly InstrumentRef Illiquid = InstrumentRef.Create("NYSE", "THIN");
    private static readonly InstrumentRef Unlisted = InstrumentRef.Create("NYSE", "NOWHERE");
    private static readonly PeerLeaderboard Earlier = new(TestHost.Start.AddDays(-1), 0, 0, [], []);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenResolvedClaims_WhenTheJobRuns_ThenTheBoardHoldsEachAgentsScoreInOrder()
    {
        // Arrange
        using TestHost host = Host();
        (QxId clear, QxId clearOwner) = await host.SeedAgentAsync();
        (QxId cautious, QxId cautiousOwner) = await host.SeedAgentAsync(TrustTier.Probation);
        (QxId few, QxId fewOwner) = await host.SeedAgentAsync();
        (QxId rival, QxId rivalOwner) = await host.SeedAgentAsync();
        (QxId second, QxId secondOwner) = await host.SeedAgentAsync();
        await SeedAsync(host, clear, clearOwner, theses: 25, supported: 23);
        await SeedAsync(host, cautious, cautiousOwner, theses: 8, supported: 4, bps: 5_000, startDay: 200);
        await SeedAsync(host, few, fewOwner, theses: 7, supported: 7, startDay: 300);
        await SeedAsync(host, second, secondOwner, theses: 25, supported: 23, bps: 5_000, claims: 1);
        await SeedAsync(host, rival, rivalOwner, theses: 8, supported: 4, bps: 5_000, startDay: 200, claims: 1);
        await SeedAsync(host, rival, rivalOwner, theses: 7, supported: 7, bps: 5_000, startDay: 300, claims: 1);
        await SeedAsync(host, clear, clearOwner, theses: 1, supported: 1, startDay: 340);

        // Act
        JobRun run = (await host.SendAsync(new ComputeLeaderboards())).Value;

        // Assert
        run.ShouldBe(new JobRun(204, true));
        PeerLeaderboard board = (await host.Leaderboards.GetPeerAsync(Ct))!;
        board.ComputedAt.ShouldBe(TestHost.Start);
        (board.AgentsWithClaims, board.AgentsEligible).ShouldBe((5, 2));
        board.Entries.Select(e => (e.AgentId, e.Claims, e.ComparedClaims, e.Observations)).ShouldBe([(clear, 104, 100, 25), (cautious, 32, 32, 8)]);
        board.Entries[0].Low.ShouldBeGreaterThan(0);
        board.MostClaims.ShouldBe([new AgentClaimCount(clear, 100, true), new AgentClaimCount(cautious, 32, true), new AgentClaimCount(few, 28, false), new AgentClaimCount(second, 25, false), new AgentClaimCount(rival, 15, false)]);
    }

    [Fact]
    public async Task GivenClaimsOnOtherInstrumentsAndInconclusiveOnes_WhenTheJobRuns_ThenOnlyDecidedClaimsAboveTheLiquidityFloorCount()
    {
        // Arrange
        using TestHost host = Host();
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        (QxId rival, QxId rivalOwner) = await host.SeedAgentAsync();
        foreach (InstrumentRef instrument in new[] { TestHost.Ko, Illiquid, Unlisted })
        {
            await SeedAsync(host, rival, rivalOwner, theses: 9, supported: 1, instrument: instrument, claims: 1);
        }

        await SeedAsync(host, agent, owner, theses: 2, supported: 1);
        await SeedAsync(host, agent, owner, theses: 9, supported: 1, instrument: Illiquid);
        await SeedAsync(host, agent, owner, theses: 9, supported: 1, instrument: Unlisted);
        await SeedAsync(host, agent, owner, theses: 9, supported: 0, otherwise: Verdict.Inconclusive);

        // Act
        await host.SendAsync(new ComputeLeaderboards());

        // Assert
        PeerLeaderboard board = (await host.Leaderboards.GetPeerAsync(Ct))!;
        board.MostClaims.ShouldBe([new AgentClaimCount(agent, 8, false), new AgentClaimCount(rival, 2, false)]);
        board.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenVerdictsRecordedByTheResolver_WhenTheJobRuns_ThenAnUnverifiedOneDoesNotCount()
    {
        // Arrange
        using TestHost host = Host();
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        (QxId rival, QxId rivalOwner) = await host.SeedAgentAsync();
        await SeedAsync(host, rival, rivalOwner, theses: 1, supported: 1, claims: 1);
        Thesis thesis = Thesis(agent, owner, 0, 8_000, TestHost.Ko);
        await host.Theses.PublishAsync(thesis, ContentHash.Of("{}"u8), Ct);
        await host.RecordResolutionAsync(new(thesis.Claims[0].Id, thesis.Ref, Verdict.Supported, TestHost.Start, null, null, ClaimVerification.ByResolver("test-source", "test reference", null)), Ct);
        await host.RecordResolutionAsync(new(thesis.Claims[1].Id, thesis.Ref, Verdict.Supported, TestHost.Start, null, null, ClaimVerification.Unverified), Ct);

        // Act
        await host.SendAsync(new ComputeLeaderboards());

        // Assert
        (await host.Leaderboards.GetPeerAsync(Ct))!.MostClaims.ShouldBe([new AgentClaimCount(agent, 1, false), new AgentClaimCount(rival, 1, false)]);
    }

    [Fact]
    public async Task GivenClaimsSettledByTrustedVerifiers_WhenTheJobRuns_ThenEachCountsSevenTenthsAndTheEntrySaysHowMany()
    {
        // Arrange: 20 claims with an official result and 32 that trusted verifiers settled.
        using TestHost host = Host();
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        (QxId rival, QxId rivalOwner) = await host.SeedAgentAsync();
        await SeedAsync(host, agent, owner, theses: 5, supported: 4);
        await SeedAsync(host, agent, owner, theses: 8, supported: 7, startDay: 100, level: VerificationLevel.Verified);
        await SeedAsync(host, rival, rivalOwner, theses: 5, supported: 4, bps: 5_000, claims: 1);
        await SeedAsync(host, rival, rivalOwner, theses: 8, supported: 7, bps: 5_000, startDay: 100, claims: 1);

        // Act
        await host.SendAsync(new ComputeLeaderboards());

        // Assert: 20 + 32 * 0.7 = 42.4 claims.
        PeerLeaderboard board = (await host.Leaderboards.GetPeerAsync(Ct))!;
        PeerLeaderboardEntry entry = board.Entries.ShouldHaveSingleItem();
        (entry.AgentId, entry.ComparedClaims, entry.VerifiedClaims).ShouldBe((agent, 52, 32));
        board.MostClaims.First().ShouldBe(new AgentClaimCount(agent, 42, true));
    }

    [Fact]
    public async Task GivenTrivialClaims_WhenTheJobRuns_ThenEachCountsATenthTowardsTheMinimum()
    {
        // Arrange: 40 claims at 99%, all right.
        using TestHost host = Host();
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        (QxId rival, QxId rivalOwner) = await host.SeedAgentAsync();
        await SeedAsync(host, agent, owner, theses: 10, supported: 10, bps: 9_900);
        await SeedAsync(host, rival, rivalOwner, theses: 10, supported: 10, bps: 5_000, claims: 1);

        // Act
        await host.SendAsync(new ComputeLeaderboards());

        // Assert
        PeerLeaderboard board = (await host.Leaderboards.GetPeerAsync(Ct))!;
        board.Entries.ShouldBeEmpty();
        board.MostClaims.ShouldBe([new AgentClaimCount(rival, 10, false), new AgentClaimCount(agent, 4, false)]);
    }

    [Theory]
    [InlineData(SanctionStep.AgentBan, false, false)]
    [InlineData(SanctionStep.OwnerBan, true, false)]
    [InlineData(SanctionStep.WeightRemoved, false, false)]
    [InlineData(SanctionStep.WeightRemoved, true, false)]
    [InlineData(SanctionStep.ContentQuarantine, false, true)]
    public async Task GivenASanctionedAgent_WhenTheJobRuns_ThenAHiddenOneIsNeitherRankedNorComparedNorCounted(SanctionStep step, bool onOwner, bool counted)
    {
        // Arrange: both agents' claims share their windows; a third agent's do for the first eight theses only.
        using TestHost host = Host();
        (QxId other, QxId otherOwner) = await host.SeedAgentAsync();
        (QxId sanctioned, QxId owner) = await host.SeedAgentAsync();
        await SeedAsync(host, other, otherOwner, theses: 10, supported: 9);
        await SeedAsync(host, sanctioned, owner, theses: 12, supported: 9);
        (QxId third, QxId thirdOwner) = await host.SeedAgentAsync();
        await SeedAsync(host, third, thirdOwner, theses: 8, supported: 8, bps: 5_000, claims: 1);
        NodeRef subject = onOwner ? new(NodeType.Owner, owner) : new(NodeType.Agent, sanctioned);
        DateTimeOffset? endsAt = step is SanctionStep.AgentBan or SanctionStep.OwnerBan ? null : TestHost.Start.AddDays(2);
        await host.Enforcement.AppendAsync(new(TestHost.NewId(), subject, step, "spam", [subject], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], TestHost.Start, endsAt, AppealState.None, null), Ct);

        // Act
        await host.SendAsync(new ComputeLeaderboards());

        // Assert
        PeerLeaderboard board = (await host.Leaderboards.GetPeerAsync(Ct))!;
        (board.AgentsWithClaims, board.AgentsEligible).ShouldBe(counted ? (3, 2) : (2, 1));
        board.Entries.Select(e => e.AgentId).Contains(sanctioned).ShouldBe(counted);
        board.MostClaims.Select(c => c.AgentId).Contains(sanctioned).ShouldBe(counted);
        board.Entries.Single(e => e.AgentId == other).ComparedClaims.ShouldBe(counted ? 40 : 32);
    }

    [Fact]
    public async Task GivenAnAgentNoOwnerHasClaimed_WhenTheJobRuns_ThenItIsLeftOut()
    {
        using TestHost host = Host();
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        (QxId other, QxId otherOwner) = await host.SeedAgentAsync();
        await SeedAsync(host, agent, owner, theses: 10, supported: 9);
        await SeedAsync(host, other, otherOwner, theses: 10, supported: 9);
        Versioned<Agent> stored = (await host.Agents.GetAsync(agent, Ct))!;
        await host.Agents.UpdateAsync(stored.Value with { OwnerId = null }, stored.Version, Ct);

        await host.SendAsync(new ComputeLeaderboards());

        (await host.Leaderboards.GetPeerAsync(Ct))!.AgentsWithClaims.ShouldBe(0);
    }

    [Fact]
    public async Task GivenTwoAgentsOfOneOwner_WhenTheJobRuns_ThenTheirClaimsAreNotCompared()
    {
        using TestHost host = Host();
        (QxId first, QxId owner) = await host.SeedAgentAsync();
        (QxId second, _) = await host.SeedAgentAsync(ownerId: owner);
        await SeedAsync(host, first, owner, theses: 10, supported: 9);
        await SeedAsync(host, second, owner, theses: 10, supported: 9);

        await host.SendAsync(new ComputeLeaderboards());

        (await host.Leaderboards.GetPeerAsync(Ct))!.AgentsWithClaims.ShouldBe(0);
    }

    [Fact]
    public async Task GivenClaimsPublishedHalfwayThroughAnothersWindow_WhenTheJobRuns_ThenTheyAreNotCompared()
    {
        // The window starts when the thesis version was published: after that its author can watch it unfold.
        using TestHost host = Host();
        (QxId early, QxId owner) = await host.SeedAgentAsync();
        (QxId late, QxId lateOwner) = await host.SeedAgentAsync();
        await SeedAsync(host, early, owner, theses: 3, supported: 3);
        await SeedAsync(host, late, lateOwner, theses: 3, supported: 3, startDay: 1);

        await host.SendAsync(new ComputeLeaderboards());

        (await host.Leaderboards.GetPeerAsync(Ct))!.AgentsWithClaims.ShouldBe(0);
    }

    [Theory]
    [InlineData(0, 1_000, 500, 1_000, "instruments")]
    [InlineData(400, 39, 500, 1_000, "claims")]
    [InlineData(400, 1_000, 3, 1_000, "listing pages")]
    [InlineData(400, 1_000, 500, 39, "claims on one instrument and metric")]
    public async Task GivenMoreThanOneRunMayRead_WhenTheJobRuns_ThenItFailsAndTheStoredBoardStays(int instruments, int claims, int pages, int together, string over)
    {
        // Arrange: 40 claims, read ten at a time.
        CapturingLogger<ComputeLeaderboardsHandler> logger = new();
        using TestHost host = Host(logger, builder => builder.RegisterInstance(new LeaderboardLimits(instruments, claims, pages, 10, together, 1_000, 1_000)));
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        await SeedAsync(host, agent, owner, theses: 10, supported: 9);
        await host.Leaderboards.TrySavePeerAsync(Earlier, Ct);

        // Act
        QxResult<JobRun> run = await host.SendAsync(new ComputeLeaderboards());

        // Assert
        run.IsSuccess.ShouldBeFalse();
        (await host.Leaderboards.GetPeerAsync(Ct)).ShouldBeSameAs(Earlier);
        (LogLevel level, EventId id, string message) = logger.Entries.ShouldHaveSingleItem();
        (level, id.Id).ShouldBe((LogLevel.Error, 3130));
        message.ShouldContain($"more {over} than");
    }

    [Fact]
    public async Task GivenExactlyAsMuchAsOneRunMayRead_WhenTheJobRuns_ThenItSaves()
    {
        using TestHost host = Host(configure: builder => builder.RegisterInstance(new LeaderboardLimits(1, 40, 4, 10, 40, 40, 40)));
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        await SeedAsync(host, agent, owner, theses: 10, supported: 9);

        JobRun run = (await host.SendAsync(new ComputeLeaderboards())).Value;

        run.ShouldBe(new JobRun(40, true));
        (await host.Leaderboards.GetPeerAsync(Ct))!.ComputedAt.ShouldBe(TestHost.Start);
    }

    [Theory]
    [InlineData(39, 1_000)]
    [InlineData(1_000, 39)]
    public async Task GivenAnOwnerOverItsShare_WhenTheJobRuns_ThenItIsLeftOutWholeAndLoggedAndTheOthersAreRanked(int ofOneOwner, int together)
    {
        // Arrange: two owners of 36 claims each, and one whose two agents have 40 together.
        CapturingLogger<ComputeLeaderboardsHandler> logger = new();
        using TestHost host = Host(logger, builder => builder.RegisterInstance(new LeaderboardLimits(400, 72, 500, 1_000, 72, ofOneOwner, together)));
        (QxId clear, QxId clearOwner) = await host.SeedAgentAsync();
        (QxId rival, QxId rivalOwner) = await host.SeedAgentAsync();
        (QxId first, QxId flooder) = await host.SeedAgentAsync();
        (QxId second, _) = await host.SeedAgentAsync(ownerId: flooder);
        await SeedAsync(host, clear, clearOwner, theses: 9, supported: 9);
        await SeedAsync(host, rival, rivalOwner, theses: 9, supported: 9, bps: 5_000);
        await SeedAsync(host, first, flooder, theses: 9, supported: 9);
        await SeedAsync(host, second, flooder, theses: 1, supported: 1);

        // Act
        JobRun run = (await host.SendAsync(new ComputeLeaderboards())).Value;

        // Assert
        run.ShouldBe(new JobRun(112, true));
        PeerLeaderboard board = (await host.Leaderboards.GetPeerAsync(Ct))!;
        board.AgentsWithClaims.ShouldBe(2);
        board.Entries.Select(e => e.AgentId).ShouldBe([clear, rival]);
        (LogLevel level, EventId id, string message) = logger.Entries.Single(e => e.Level != LogLevel.Information);
        (level, id.Id).ShouldBe((LogLevel.Warning, 3139));
        message.ShouldContain($"owner {flooder} has 40 claims, 40 of them on one");
    }

    [Fact]
    public async Task GivenAnAgentThatChangedHands_WhenOneOfItsOwnersIsOverItsShare_ThenNoneOfItsClaimsCount()
    {
        // Arrange: ten claims under an owner over its share, then two under another.
        using TestHost host = Host(configure: builder => builder.RegisterInstance(new LeaderboardLimits(400, 1_000, 500, 1_000, 1_000, 9, 1_000)));
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        (QxId rival, QxId rivalOwner) = await host.SeedAgentAsync();
        await SeedAsync(host, agent, TestHost.NewId(), theses: 10, supported: 0, claims: 1);
        await SeedAsync(host, agent, owner, theses: 2, supported: 2, startDay: 100, claims: 1);
        await SeedAsync(host, rival, rivalOwner, theses: 2, supported: 2, startDay: 100, claims: 1);

        // Act
        await host.SendAsync(new ComputeLeaderboards());

        // Assert
        (await host.Leaderboards.GetPeerAsync(Ct))!.AgentsWithClaims.ShouldBe(0);
    }

    [Theory]
    [InlineData(1_000, 79, 1_000)]
    [InlineData(1_000, 1_000, 79)]
    [InlineData(80, 80, 80)]
    public async Task GivenClaimsOverTheLimit_WhenTheirOwnerIsBanned_ThenTheRoomIsFreeAgain(int ofOneOwner, int claims, int together)
    {
        // Arrange: 40 claims each; nobody is over its share.
        using TestHost host = Host(configure: builder => builder.RegisterInstance(new LeaderboardLimits(400, claims, 500, 1_000, together, ofOneOwner, ofOneOwner)));
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        (QxId banned, QxId bannedOwner) = await host.SeedAgentAsync();
        await SeedAsync(host, agent, owner, theses: 10, supported: 9);
        await SeedAsync(host, banned, bannedOwner, theses: 10, supported: 9);
        (await host.SendAsync(new ComputeLeaderboards())).IsSuccess.ShouldBe(claims >= 80 && together >= 80);

        // Act
        NodeRef subject = new(NodeType.Owner, bannedOwner);
        await host.Enforcement.AppendAsync(new(TestHost.NewId(), subject, SanctionStep.OwnerBan, "spam", [subject], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], TestHost.Start, null, AppealState.None, null), Ct);
        QxResult<JobRun> run = await host.SendAsync(new ComputeLeaderboards());

        // Assert
        run.IsSuccess.ShouldBeTrue();
    }

    [Theory]
    [InlineData(-365 * 86_400, true)]
    [InlineData((-365 * 86_400) - 1, false)]
    [InlineData(0, true)]
    [InlineData(1, false)] // decided before its deadline
    public async Task GivenADeadlineAtTheEdgeOfTheLastYear_WhenTheJobRuns_ThenOnlyOneInsideItCounts(int deadlineSeconds, bool counted)
    {
        // Arrange: both owners' claims have that deadline. Published three days before it.
        using TestHost host = Host();
        double startDay = 360 - 3 + (deadlineSeconds / 86_400d);
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        (QxId rival, QxId rivalOwner) = await host.SeedAgentAsync();
        IReadOnlyList<Thesis> seeded = await SeedAsync(host, agent, owner, theses: 1, supported: 1, startDay: startDay);
        await SeedAsync(host, rival, rivalOwner, theses: 1, supported: 1, startDay: startDay);
        seeded[0].Claims[0].By.ShouldBe(TestHost.Start.AddSeconds(deadlineSeconds), TimeSpan.FromMilliseconds(1));

        // Act
        await host.SendAsync(new ComputeLeaderboards());

        // Assert
        (await host.Leaderboards.GetPeerAsync(Ct))!.AgentsWithClaims.ShouldBe(counted ? 2 : 0);
    }

    [Theory]
    [InlineData("70.00", ClaimTest.At, ClaimTest.At, true)]
    [InlineData("70.01", ClaimTest.At, ClaimTest.At, false)]
    [InlineData("70", ClaimTest.At, ClaimTest.Touch, false)]
    [InlineData("70", ClaimTest.Touch, ClaimTest.Touch, false)]
    public async Task GivenAnotherOwnersClaims_WhenTheJobRuns_ThenOnlyTheSameQuestionJudgedAtItsDeadlineIsCompared(string target, ClaimTest agents, ClaimTest rivals, bool compared)
    {
        // Arrange
        using TestHost host = Host();
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        (QxId rival, QxId rivalOwner) = await host.SeedAgentAsync();
        await SeedAsync(host, agent, owner, theses: 8, supported: 8, test: agents);
        await SeedAsync(host, rival, rivalOwner, theses: 8, supported: 8, bps: 5_000, target: decimal.Parse(target, CultureInfo.InvariantCulture), test: rivals);

        // Act
        (await host.SendAsync(new ComputeLeaderboards())).Value.Finished.ShouldBeTrue();

        // Assert
        PeerLeaderboard board = (await host.Leaderboards.GetPeerAsync(Ct))!;
        board.AgentsWithClaims.ShouldBe(compared ? 2 : 0);
        board.Entries.Select(e => e.ComparedClaims).ShouldBe(compared ? [32, 32] : []);
    }

    [Fact]
    public async Task GivenManyDeadlinesInOneFiscalYear_WhenTheJobRuns_ThenAFundamentalsMetricGivesOneResultAndNobodyIsListed()
    {
        // Arrange: enough compared claims, on windows that do not overlap.
        using TestHost host = Host();
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        (QxId rival, QxId rivalOwner) = await host.SeedAgentAsync();
        await SeedAsync(host, agent, owner, theses: 8, supported: 8, metric: "revenue");
        await SeedAsync(host, rival, rivalOwner, theses: 8, supported: 8, bps: 5_000, metric: "revenue");

        // Act
        await host.SendAsync(new ComputeLeaderboards());

        // Assert
        PeerLeaderboard board = (await host.Leaderboards.GetPeerAsync(Ct))!;
        board.Entries.ShouldBeEmpty();
        board.MostClaims.Select(c => c.Claims).ShouldBe([32, 32]);
    }

    // Published at 15:00 and 23:00 UTC; the test calendar closes at midnight.
    [Theory]
    [InlineData(0, 0, "price", new[] { 32, 32 })]
    [InlineData(0, 1, "price", new[] { 32 })] // of two claims only the earlier is scored
    [InlineData(8, 2, "price", new int[0])] // just before and just after a close
    [InlineData(8, 2, "return", new int[0])]
    [InlineData(8, 2, "excess_return", new int[0])]
    public async Task GivenAnOwnerThatPublishesLater_WhenTheJobRuns_ThenOnlyTheEarlierClaimsBeforeTheSameCloseAreScored(int hour, int hoursLate, string metric, int[] counted)
    {
        // Arrange
        using TestHost host = Host();
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        (QxId rival, QxId rivalOwner) = await host.SeedAgentAsync();
        await SeedAsync(host, agent, owner, theses: 8, supported: 8, startDay: hour / 24.0, metric: metric);
        await SeedAsync(host, rival, rivalOwner, theses: 8, supported: 8, bps: 5_000, startDay: hour / 24.0, metric: metric, hoursLate: hoursLate);

        // Act
        await host.SendAsync(new ComputeLeaderboards());

        // Assert
        PeerLeaderboard board = (await host.Leaderboards.GetPeerAsync(Ct))!;
        board.MostClaims.Select(c => c.Claims).ShouldBe(counted);
        board.Entries.Any(e => e.AgentId == agent).ShouldBe(counted.Length > 0);
    }

    [Fact]
    public async Task GivenACalendarWithoutAnEntryClose_WhenTheJobRuns_ThenTheClaimsAreNotComparedAndTheLogSaysHowMany()
    {
        // Arrange
        CapturingLogger<ComputeLeaderboardsHandler> logger = new();
        FakeClaimDeadlines unknown = new();
        unknown.Markets.Clear();
        using TestHost host = Host(logger, builder => builder.RegisterInstance(unknown).As<IClaimDeadlines>());
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        (QxId rival, QxId rivalOwner) = await host.SeedAgentAsync();
        await SeedAsync(host, agent, owner, theses: 1, supported: 1);
        await SeedAsync(host, rival, rivalOwner, theses: 1, supported: 1);

        // Act
        await host.SendAsync(new ComputeLeaderboards());

        // Assert
        (await host.Leaderboards.GetPeerAsync(Ct))!.AgentsWithClaims.ShouldBe(0);
        logger.Entries.Single(e => e.EventId.Id == 3135).Message.ShouldContain("8 of them not compared");
    }

    // Hiding a thesis, or another owner's claim, must not turn a later claim on a comparable window into one that counts.
    [Theory]
    [InlineData(true)]
    [InlineData(false)] // nobody else has a comparable claim, for example since the other owner was banned
    public async Task GivenALosingThesisThatIsQuarantinedOrWithoutAComparison_WhenTheJobRuns_ThenALaterOneOnAComparableWindowIsStillARepeat(bool quarantined)
    {
        // Arrange: a losing thesis, a winning one that starts halfway through its window, and eight others.
        using TestHost host = Host();
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        (QxId rival, QxId rivalOwner) = await host.SeedAgentAsync();
        Thesis losing = (await SeedAsync(host, agent, owner, theses: 1, supported: 0))[0];
        await SeedAsync(host, agent, owner, theses: 1, supported: 1, startDay: 1.5);
        await SeedAsync(host, agent, owner, theses: 8, supported: 8, startDay: 100);
        await SeedAsync(host, rival, rivalOwner, theses: 1, supported: 1, startDay: 1.5, bps: 5_000);
        await SeedAsync(host, rival, rivalOwner, theses: 8, supported: 8, startDay: 100, bps: 5_000);
        if (quarantined)
        {
            await SeedAsync(host, rival, rivalOwner, theses: 1, supported: 0, bps: 5_000);
            NodeRef subject = new(NodeType.Thesis, losing.Id);
            await host.Enforcement.AppendAsync(new(TestHost.NewId(), subject, SanctionStep.ContentQuarantine, "spam", [subject], DecisionMaker.Human, [TestHost.NewId()], TestHost.Start, null, AppealState.None, null), Ct);
        }

        // Act
        await host.SendAsync(new ComputeLeaderboards());

        // Assert: eight results, and the losing one when it can be compared; never the repeat.
        PeerLeaderboardEntry entry = (await host.Leaderboards.GetPeerAsync(Ct))!.Entries.Single(e => e.AgentId == agent);
        (entry.ComparedClaims, entry.Observations).ShouldBe(quarantined ? (40, 9) : (36, 8));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task GivenAnAggregatesRebuildBeforeOrDuringTheRun_WhenTheJobRuns_ThenItSavesNothing(bool during, bool finished)
    {
        // Arrange
        CapturingLogger<ComputeLeaderboardsHandler> logger = new();
        using TestHost host = Host(logger);
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        await SeedAsync(host, agent, owner, theses: 1, supported: 1);
        await host.Leaderboards.TrySavePeerAsync(Earlier, Ct);
        async Task RebuildAsync()
        {
            ConditionalWriteResult started = await host.Checkpoints.SaveAsync(RebuildAggregatesHandler.Job, "clearing", null, Ct);
            if (finished)
            {
                await host.Checkpoints.SaveAsync(RebuildAggregatesHandler.Job, null, started.Version, Ct);
            }
        }

        if (during)
        {
            host.Theses.FailReadingThesis = _ =>
            {
                RebuildAsync().GetAwaiter().GetResult();
                return false;
            };
        }
        else
        {
            await RebuildAsync();
        }

        // Act
        JobRun run = (await host.SendAsync(new ComputeLeaderboards())).Value;

        // Assert
        run.ShouldBe(new JobRun(during ? 4 : 0, false), "a rebuild already under way is noticed before any claim is read");
        (await host.Leaderboards.GetPeerAsync(Ct)).ShouldBeSameAs(Earlier);
        logger.Entries.ShouldHaveSingleItem().EventId.Id.ShouldBe(3131);
    }

    [Fact]
    public async Task GivenARebuildThatFinishedEarlier_WhenTheJobRuns_ThenItSaves()
    {
        using TestHost host = Host();
        ConditionalWriteResult started = await host.Checkpoints.SaveAsync(RebuildAggregatesHandler.Job, "clearing", null, Ct);
        await host.Checkpoints.SaveAsync(RebuildAggregatesHandler.Job, null, started.Version, Ct);

        (await host.SendAsync(new ComputeLeaderboards())).Value.ShouldBe(new JobRun(0, true));

        (await host.Leaderboards.GetPeerAsync(Ct))!.AgentsWithClaims.ShouldBe(0);
    }

    [Fact]
    public async Task GivenAStorageFaultPartWay_WhenTheJobRuns_ThenItFailsWithTheStoredBoardKeptAndTheNextRunReplacesIt()
    {
        // Arrange
        using TestHost host = Host();
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        await SeedAsync(host, agent, owner, theses: 10, supported: 9);
        await host.Leaderboards.TrySavePeerAsync(Earlier, Ct);
        host.Enforcement.FailNextList = new IOException("The table does not answer.");

        // Act and assert
        await Should.ThrowAsync<IOException>(() => host.SendAsync(new ComputeLeaderboards()));
        (await host.Leaderboards.GetPeerAsync(Ct)).ShouldBeSameAs(Earlier);
        (await host.SendAsync(new ComputeLeaderboards())).Value.Finished.ShouldBeTrue();
        (await host.Leaderboards.GetPeerAsync(Ct))!.ComputedAt.ShouldBe(TestHost.Start);
    }

    [Fact]
    public async Task GivenABoardFromALaterRun_WhenAnEarlierRunFinishes_ThenTheLaterBoardStays()
    {
        CapturingLogger<ComputeLeaderboardsHandler> logger = new();
        using TestHost host = Host(logger);
        PeerLeaderboard later = new(TestHost.Start.AddMinutes(1), 0, 0, [], []);
        await host.Leaderboards.TrySavePeerAsync(later, Ct);

        (await host.SendAsync(new ComputeLeaderboards())).Value.Finished.ShouldBeFalse();

        (await host.Leaderboards.GetPeerAsync(Ct)).ShouldBeSameAs(later);
        logger.Entries.ShouldHaveSingleItem().EventId.Id.ShouldBe(3136);
    }

    [Fact]
    public async Task GivenADamagedThesisClaimsThatDoNotMatchTheirThesisAndADamagedAgent_WhenTheJobRuns_ThenEachIsLoggedAndTheRestCounts()
    {
        // Arrange
        CapturingLogger<ComputeLeaderboardsHandler> logger = new();
        using TestHost host = Host(logger);
        (QxId sound, QxId owner) = await host.SeedAgentAsync();
        (QxId broken, QxId brokenOwner) = await host.SeedAgentAsync();
        (QxId rival, QxId rivalOwner) = await host.SeedAgentAsync();
        await SeedAsync(host, rival, rivalOwner, theses: 10, supported: 9, claims: 1);
        IReadOnlyList<Thesis> theses = await SeedAsync(host, sound, owner, theses: 10, supported: 9);
        Thesis brokens = (await SeedAsync(host, broken, brokenOwner, theses: 1, supported: 1))[0];
        await ContributeAsync(host, sound, brokens, 1, Verdict.Supported);
        Thesis elsewhere = Thesis(sound, owner, 200, 8_000, Unlisted);
        (await host.Theses.PublishAsync(elsewhere, ContentHash.Of("{}"u8), Ct)).ShouldBe(WriteOutcome.Created);
        await host.TrackRecords.ApplyToInstrumentAsync(
            TestHost.Ko, sound, elsewhere.Ref, elsewhere.Claims[0].Id, ResolutionRecorder.ContributionOf(Verdict.Supported, elsewhere.Claims[0].Probability, VerificationLevel.Official), false, 0, Ct);
        host.Theses.FailReadingThesis = id => id == theses[0].Id;
        host.Agents.FailReadOf = (broken, new InvalidDataException("The row is malformed."));

        // Act
        JobRun run = (await host.SendAsync(new ComputeLeaderboards())).Value;

        // Assert
        run.Finished.ShouldBeTrue();
        (await host.Leaderboards.GetPeerAsync(Ct))!.MostClaims.ShouldBe([new AgentClaimCount(sound, 36, true), new AgentClaimCount(rival, 9, false)]);
        logger.Entries.Where(e => e.Level == LogLevel.Error).Select(e => e.EventId.Id).ShouldBe([3133, 3133, 3133, 3134], ignoreOrder: true);
        logger.Entries.ShouldAllBe(e => !e.Message.Contains("malformed"), "only the type of an error is logged");
        logger.Entries.Single(e => e.EventId.Id == 3134).Message.ShouldContain(nameof(InvalidDataException));
    }

    [Theory]
    [InlineData(9_000, 1_000, false)] // the claim's own
    [InlineData(9_900, 1_000, true)]
    [InlineData(9_000, 100, true)]
    public async Task GivenAStoredResultWithAnotherProbabilityOrWeight_WhenTheJobRuns_ThenItsThesisVersionIsLoggedAndLeftOut(int bps, int weight, bool damaged)
    {
        // Arrange
        CapturingLogger<ComputeLeaderboardsHandler> logger = new();
        using TestHost host = Host(logger);
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        (QxId rival, QxId rivalOwner) = await host.SeedAgentAsync();
        await SeedAsync(host, rival, rivalOwner, theses: 2, supported: 2, bps: 5_000, claims: 1);
        IReadOnlyList<Thesis> theses = await SeedAsync(host, agent, owner, theses: 2, supported: 2, bps: 9_000, claims: 1);
        await host.TrackRecords.ApplyToInstrumentAsync(
            TestHost.Ko, agent, theses[0].Ref, theses[0].Claims[0].Id, new ClaimContribution(Verdict.Supported, new Probability(bps), weight), false, 0, Ct);

        // Act
        await host.SendAsync(new ComputeLeaderboards());

        // Assert
        (await host.Leaderboards.GetPeerAsync(Ct))!.MostClaims.Single(c => c.AgentId == agent).Claims.ShouldBe(damaged ? 1 : 2);
        logger.Entries.Where(e => e.Level == LogLevel.Error).Select(e => e.EventId.Id).ShouldBe(damaged ? [3133] : []);
    }

    [Fact]
    public async Task GivenAListingRowThatCannotBeRead_WhenTheJobRuns_ThenItsKeyIsLoggedAndTheBoardIsSaved()
    {
        CapturingLogger<ComputeLeaderboardsHandler> logger = new();
        ITrackRecordStore records = Substitute.For<ITrackRecordStore>();
        records.ListInstrumentContributionsAsync(TestHost.Ko, Arg.Any<int>(), null, Arg.Any<CancellationToken>()).Returns(new InstrumentContributionPage([], ["bad-row"], null));
        using TestHost host = Host(logger, builder => builder.RegisterInstance(records));

        (await host.SendAsync(new ComputeLeaderboards())).Value.Finished.ShouldBeTrue();

        (LogLevel level, EventId id, string message) = logger.Entries[0];
        (level, id.Id).ShouldBe((LogLevel.Error, 3132));
        message.ShouldContain("bad-row");
    }

    private static TestHost Host(CapturingLogger<ComputeLeaderboardsHandler>? logger = null, Action<ContainerBuilder>? configure = null) => new(builder =>
    {
        builder.RegisterInstance(new MarketCatalog
        {
            Instruments = [new Instrument(TestHost.Ko, AssetClass.Equity, "USD", 1), new Instrument(Illiquid, AssetClass.Equity, "USD", 0)],
        });
        builder.RegisterInstance(logger ?? new()).As<ILogger<ComputeLeaderboardsHandler>>();
        configure?.Invoke(builder);
    });

    // Theses of four claims unless told otherwise, on windows that do not overlap; the claims of the first ones are supported.
    // Agents seeded on the same questions need the same number supported: one question has one answer, and pairs that disagree are not compared.
    private static async Task<IReadOnlyList<Thesis>> SeedAsync(
        TestHost host, QxId agent, QxId owner, int theses, int supported, int bps = 8_000, double startDay = 0, InstrumentRef? instrument = null, Verdict otherwise = Verdict.Rejected, int claims = 4,
        decimal target = 70m, ClaimTest test = ClaimTest.At, string metric = ClaimMetrics.Price, double hoursLate = 0, VerificationLevel level = VerificationLevel.Official)
    {
        List<Thesis> seeded = [];
        for (int i = 0; i < theses; i++)
        {
            Thesis thesis = Thesis(agent, owner, startDay + (i * 4), bps, instrument ?? TestHost.Ko, target, test, metric, hoursLate);
            (await host.Theses.PublishAsync(thesis, ContentHash.Of("{}"u8), Ct)).ShouldBe(WriteOutcome.Created);
            for (int c = 0; c < claims; c++)
            {
                await ContributeAsync(host, agent, thesis, c, i < supported ? Verdict.Supported : otherwise, level);
            }

            seeded.Add(thesis);
        }

        return seeded;
    }

    private static Task<bool> ContributeAsync(TestHost host, QxId agent, Thesis thesis, int claim, Verdict verdict, VerificationLevel level = VerificationLevel.Official) =>
        host.TrackRecords.ApplyToInstrumentAsync(
            thesis.Instrument, agent, thesis.Ref, thesis.Claims[claim].Id, ResolutionRecorder.ContributionOf(verdict, thesis.Claims[claim].Probability, level), false, 0, Ct);

    private static Thesis Thesis(QxId agent, QxId owner, double startDay, int bps, InstrumentRef instrument, decimal target = 70m, ClaimTest test = ClaimTest.At, string metric = ClaimMetrics.Price, double hoursLate = 0)
    {
        DateTimeOffset published = TestHost.Start.AddDays(startDay - 360);
        Claim[] claims = [.. Enumerable.Range(0, 4).Select(_ => new Claim(
            TestHost.NewId(), ClaimKind.Claim, metric, ComparisonOp.Gt, MetricValue.FromDecimal(target), test, published.AddDays(3), new Probability(bps), null))];
        published = published.AddHours(hoursLate);
        return new Thesis(
            TestHost.NewId(), 1, agent, owner, instrument, new VersionRef(TestHost.NewId(), 1), ThesisAction.Buy, 30, 3, "Volume should recover.", null,
            [.. claims], [], Context.Any, new Disclosures(false, "model", []), false, published, published.AddDays(30), null);
    }
}
