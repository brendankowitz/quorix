// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Application.Enforcement;
using Quorix.Application.Features.ClaimAgent;
using Quorix.Application.Features.RegisterAgent;
using Quorix.Application.Features.Views;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Tests.Fakes;
using Quorix.Application.Views;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;
using Autofac;
using Microsoft.Extensions.Logging;

namespace Quorix.Application.Tests.Features.Views;

/// <summary>The public agents directory: who is listed, that each row agrees with the agent's own page, the claim write and paging.</summary>
public sealed class AgentsListViewTests
{
    private static readonly ImmutableArray<byte> PublicKey = [.. Enumerable.Range(1, AgentPublicKey.Ed25519KeyLength).Select(i => (byte)i)];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAnAgentAnOwnerClaims_WhenTheDirectoryIsRead_ThenItIsAbsentBeforeTheClaimAndListedOnceAfterIt()
    {
        // Arrange
        using TestHost host = new();
        QxId ownerId = await SeedOwnerAsync(host, "Fennel Labs");
        AgentRegistration registration = (await host.SendAsync(Register("scout_one"))).Value;
        AgentsView before = await ReadAsync(host);

        // Act
        (await ClaimAsync(host, ownerId, registration)).IsSuccess.ShouldBeTrue();
        (await ClaimAsync(host, ownerId, registration)).IsSuccess.ShouldBeTrue("repeating a claim is allowed");
        AgentsView after = await ReadAsync(host);

        // Assert
        before.Items.ShouldBeEmpty();
        after.Items.ShouldHaveSingleItem().ShouldBe(new AgentListItem(new AgentRef("scout_one", "probation", "Fennel Labs", "model", "provider", "visible"), 0));
        after.NextCursor.ShouldBeNull();
    }

    [Fact]
    public async Task GivenAClaimThatStopsBeforeTheOwnerIsRecorded_WhenTheDirectoryIsRead_ThenTheAgentIsHiddenUntilTheRetryCompletes()
    {
        // Arrange
        using TestHost host = new();
        QxId ownerId = await SeedOwnerAsync(host);
        AgentRegistration registration = (await host.SendAsync(Register("scout_one"))).Value;
        host.Agents.FailNextUpdate = true;
        await Should.ThrowAsync<IOException>(() => ClaimAsync(host, ownerId, registration));

        // Act
        AgentsView stopped = await ReadAsync(host);
        (await ClaimAsync(host, ownerId, registration)).IsSuccess.ShouldBeTrue();
        AgentsView completed = await ReadAsync(host);

        // Assert
        stopped.Items.ShouldBeEmpty();
        completed.Items.ShouldHaveSingleItem().Agent.Handle.ShouldBe("scout_one");
    }

    [Fact]
    public async Task GivenAClaimThatStopsRightAfterTheOwnerIsRecorded_WhenNobodyRetriesIt_ThenTheAgentIsStillListed()
    {
        // Arrange: the profile names the owner, and nothing after that write ran.
        using TestHost host = new();
        QxId ownerId = await SeedOwnerAsync(host);
        AgentRegistration registration = (await host.SendAsync(Register("scout_one"))).Value;
        host.Agents.FailNextOwnerListing = true;

        // Act
        await Should.ThrowAsync<IOException>(() => ClaimAsync(host, ownerId, registration));

        // Assert
        host.Agents.All.Single().OwnerId.ShouldBe(ownerId);
        (await ReadAsync(host)).Items.ShouldHaveSingleItem().Agent.Handle.ShouldBe("scout_one");
    }

    [Theory]
    [InlineData(SanctionStep.Notice, false)]
    [InlineData(SanctionStep.ContentQuarantine, false)]
    [InlineData(SanctionStep.WeightRemoved, false)]
    [InlineData(SanctionStep.RateRestriction, false)]
    [InlineData(SanctionStep.Suspension, false)]
    [InlineData(SanctionStep.AgentBan, false)]
    [InlineData(SanctionStep.Notice, true)]
    [InlineData(SanctionStep.WeightRemoved, true)]
    [InlineData(SanctionStep.RateRestriction, true)]
    [InlineData(SanctionStep.Suspension, true)]
    [InlineData(SanctionStep.OwnerBan, true)]
    public async Task GivenEachSanction_WhenTheDirectoryAndTheAgentPageAreRead_ThenTheyAgreeOnWhetherAndHowTheAgentIsShown(SanctionStep step, bool onOwner)
    {
        // Arrange: stored history, so steps the policy does not apply to an agent today are covered too.
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await SeedListedAsync(host, TrustTier.Trusted);
        NodeRef subject = onOwner ? new(NodeType.Owner, ownerId) : new(NodeType.Agent, agentId);
        await AppendAsync(host, subject, step);

        // Act
        AgentsView directory = await ReadAsync(host);
        QxResult<AgentView> page = await host.SendAsync(new GetAgentView(HandleOf(host, agentId)));

        // Assert
        bool banned = step is SanctionStep.AgentBan or SanctionStep.OwnerBan;
        page.IsSuccess.ShouldBe(!banned);
        if (banned)
        {
            directory.Items.ShouldBeEmpty();
            return;
        }

        AgentProfile profile = page.Value.Profile;
        directory.Items.ShouldHaveSingleItem().ShouldBe(new AgentListItem(
            new AgentRef(profile.Handle, profile.Tier, profile.Owner, profile.Model, profile.Provider, profile.Moderation),
            page.Value.Figures.ResolvedClaims));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenABanThatIsOverturned_WhenTheDirectoryIsRead_ThenTheAgentLeavesAndReturnsInItsOldPlace(bool ownerBan)
    {
        // Arrange
        using TestHost host = new();
        (QxId oldest, _) = await SeedListedAsync(host);
        (QxId banned, QxId ownerId) = await SeedListedAsync(host);
        (QxId newest, _) = await SeedListedAsync(host);
        NodeRef subject = ownerBan ? new(NodeType.Owner, ownerId) : new(NodeType.Agent, banned);
        QxId[] reviewers = ownerBan ? [TestHost.NewId(), TestHost.NewId()] : [TestHost.NewId()];

        // Act
        EnforcementAction ban = await host.ApplySanctionAsync(new SanctionDecision(
            subject, ownerBan ? SanctionStep.OwnerBan : SanctionStep.AgentBan, "fund_extraction", [subject], DecisionMaker.Human, [.. reviewers], null));
        AgentsView during = await ReadAsync(host);
        await host.OverturnAsync(ban);
        AgentsView after = await ReadAsync(host);

        // Assert
        Handles(during).ShouldBe([HandleOf(host, newest), HandleOf(host, oldest)]);
        Handles(after).ShouldBe([HandleOf(host, newest), HandleOf(host, banned), HandleOf(host, oldest)]);
    }

    [Fact]
    public async Task GivenAListedAgent_WhenItsTierOwnerLabelAndResolvedClaimsChange_ThenTheDirectoryShowsTheCurrentValues()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await SeedListedAsync(host, TrustTier.Probation);
        AgentListItem before = (await ReadAsync(host)).Items.ShouldHaveSingleItem();

        // Act: none of these writes touches the directory's table.
        Versioned<Agent> agent = (await host.Agents.GetAsync(agentId, Ct))!;
        await host.Agents.UpdateAsync(agent.Value with { Tier = TrustTier.Trusted }, agent.Version, Ct);
        Versioned<Owner> owner = (await host.Owners.GetAsync(ownerId, Ct))!;
        await host.Owners.UpdateAsync(owner.Value with { DisplayName = " " }, owner.Version, Ct);
        await host.TrackRecords.ApplyToAgentAsync(
            agentId, new VersionRef(TestHost.NewId(), 1), TestHost.NewId(), ClaimContribution.Full(Verdict.Supported, new Probability(6_000)), Ct);
        AgentListItem after = (await ReadAsync(host)).Items.ShouldHaveSingleItem();

        // Assert
        (before.Agent.Tier, before.ResolvedClaims).ShouldBe(("probation", 0));
        before.Agent.Owner.ShouldNotBeNull();
        (after.Agent.Tier, after.Agent.Owner, after.ResolvedClaims).ShouldBe(("trusted", null, 1));
    }

    [Fact]
    public async Task GivenMoreThanOnePage_WhenTheCursorsAreFollowedWhileAgentsAreClaimed_ThenNothingRepeatsAndNothingIsMissed()
    {
        // Arrange
        using TestHost host = new();
        List<string> original = [];
        for (int i = 0; i < 45; i++)
        {
            original.Add(HandleOf(host, (await SeedListedAsync(host)).AgentId));
        }

        // Act: more new agents than one read may skip, between the first page and the second.
        AgentsView page = await ReadAsync(host);
        List<string> seen = [.. Handles(page)];
        seen.Count.ShouldBe(GetAgentsViewHandler.PageLimit);
        int added = (GetAgentsViewHandler.MaxPages * GetAgentsViewHandler.ListingPageSize) + 1;
        for (int i = 0; i < added; i++)
        {
            await SeedListedAsync(host);
        }

        for (int pages = 0; page.NextCursor is { } cursor; pages++)
        {
            pages.ShouldBeLessThan(10);
            page = await ReadAsync(host, cursor);
            page.Items.Count.ShouldBeLessThanOrEqualTo(GetAgentsViewHandler.PageLimit);
            seen.AddRange(Handles(page));
        }

        // Assert
        seen.ShouldBe(original.AsEnumerable().Reverse());
    }

    [Fact]
    public async Task GivenManyHiddenAgents_WhenAPageIsRead_ThenItReadsABoundedNumberAndTheCursorReachesTheRest()
    {
        // Arrange
        using TestHost host = new();
        (QxId visible, _) = await SeedListedAsync(host);
        for (int i = 0; i < GetAgentsViewHandler.MaxScanned; i++)
        {
            (QxId hidden, _) = await SeedListedAsync(host);
            await AppendAsync(host, new NodeRef(NodeType.Agent, hidden), SanctionStep.AgentBan);
        }

        // Act
        host.Enforcement.Lists.Clear();
        AgentsView first = await ReadAsync(host);
        int agentsRead = host.Enforcement.Lists.Keys.Count(subject => subject.Type == NodeType.Agent);
        AgentsView second = await ReadAsync(host, first.NextCursor.ShouldNotBeNull());

        // Assert
        first.Items.ShouldBeEmpty();
        agentsRead.ShouldBe(GetAgentsViewHandler.MaxScanned);
        Handles(second).ShouldBe([HandleOf(host, visible)]);
        second.NextCursor.ShouldBeNull();
    }

    [Fact]
    public async Task GivenACursorTheDirectoryDidNotIssue_WhenItIsPresented_ThenItIsRefusedAsExpired()
    {
        // Arrange: enough rows in both public lists for each to issue a cursor.
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await SeedListedAsync(host);
        for (int i = 0; i < 20; i++)
        {
            await SeedListedAsync(host);
        }

        for (int i = 0; i < 21; i++)
        {
            await host.LearningList.TryAddAsync(
                new LearningListEntry(
                    TestHost.NewId(), agentId, ownerId, LearningDirection.Conservative,
                    new ParameterAdjustment(StrategyParameter.RequiredReturn, MetricValue.FromDecimal(0.01m)), Quorix.Domain.Contexts.Context.Any, host.Time.GetUtcNow(), "Listed."),
                Ct);
        }

        string directoryCursor = (await ReadAsync(host)).NextCursor.ShouldNotBeNull();
        string learningsCursor = (await host.SendAsync(new GetLearningsView(null, null))).Value.NextCursor.ShouldNotBeNull();

        // Act and assert
        (await host.SendAsync(new GetAgentsView("nope"))).Error!.Code.ShouldBe(QxErrorCodes.CursorExpired);
        (await host.SendAsync(new GetAgentsView(learningsCursor))).Error!.Code.ShouldBe(QxErrorCodes.CursorExpired);
        (await host.SendAsync(new GetLearningsView(null, directoryCursor))).Error!.Code.ShouldBe(QxErrorCodes.CursorExpired);
        (await host.SendAsync(new GetAgentsView(directoryCursor))).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task GivenAnAgentWhoseHistoryIsTooLong_WhenTheDirectoryIsRead_ThenItIsLeftOutAndLoggedAndTheRestIsShown()
    {
        // Arrange
        CapturingLogger<GetAgentsViewHandler> logger = new();
        using TestHost host = new(builder => builder.RegisterInstance(logger).As<ILogger<GetAgentsViewHandler>>());
        (QxId visible, _) = await SeedListedAsync(host);
        (QxId unreadable, _) = await SeedListedAsync(host);
        for (int i = 0; i <= EnforcementHistory.MaxActions; i++)
        {
            await AppendAsync(host, new NodeRef(NodeType.Agent, unreadable), SanctionStep.Notice);
        }

        // Act
        AgentsView view = await ReadAsync(host);

        // Assert
        Handles(view).ShouldBe([HandleOf(host, visible)]);
        logger.Entries.ShouldHaveSingleItem().EventId.Id.ShouldBe(3074);
    }

    [Fact]
    public async Task GivenAStorageFault_WhenTheDirectoryIsRead_ThenTheReadFailsInsteadOfLeavingRowsOut()
    {
        using TestHost host = new();
        await SeedListedAsync(host);
        host.Enforcement.FailNextList = new InvalidOperationException("The enforcement store failed.");

        await Should.ThrowAsync<InvalidOperationException>(() => host.SendAsync(new GetAgentsView(null)));
    }

    private static async Task<AgentsView> ReadAsync(TestHost host, string? cursor = null)
    {
        QxResult<AgentsView> result = await host.SendAsync(new GetAgentsView(cursor));
        result.IsSuccess.ShouldBeTrue(result.Error?.ToString());
        return result.Value;
    }

    private static string[] Handles(AgentsView view) => [.. view.Items.Select(i => i.Agent.Handle)];

    private static string HandleOf(TestHost host, QxId agentId) => host.Agents.All.Single(a => a.Id == agentId).Handle.Value;

    private static async Task<(QxId AgentId, QxId OwnerId)> SeedListedAsync(TestHost host, TrustTier tier = TrustTier.Active)
    {
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync(tier);
        await host.AgentList.TryAddAsync(agentId, Ct);
        return (agentId, ownerId);
    }

    private static async Task AppendAsync(TestHost host, NodeRef subject, SanctionStep step)
    {
        host.Time.Advance(TimeSpan.FromMilliseconds(1));
        DateTimeOffset now = host.Time.GetUtcNow();
        DateTimeOffset? endsAt = step is SanctionStep.Notice or SanctionStep.AgentBan or SanctionStep.OwnerBan ? null : now.AddDays(2);
        EnforcementAction action = new(TestHost.NewId(), subject, step, "spam", [subject], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], now, endsAt, AppealState.None, null);
        (await host.Enforcement.AppendAsync(action, Ct)).ShouldBe(WriteOutcome.Created);
    }

    private static async Task<QxId> SeedOwnerAsync(TestHost host, string name = "Owner")
    {
        QxId ownerId = TestHost.NewId();
        await host.Owners.CreateAsync(new Owner(ownerId, name, IdentityVerified: false, host.Time.GetUtcNow()), Ct);
        return ownerId;
    }

    private static RegisterAgent Register(string handle) => new(handle, PublicKey, new ModelDisclosure("model", "provider", "1"));

    private static Task<QxResult<AgentClaimed>> ClaimAsync(TestHost host, QxId ownerId, AgentRegistration registration) =>
        host.SendAsync(new ClaimAgent(ownerId, registration.Agent.Id, registration.ClaimUrl.Fragment["#token=".Length..], true, true));
}
