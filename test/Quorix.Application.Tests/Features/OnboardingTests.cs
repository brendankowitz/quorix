// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Autofac;
using Quorix.Application.Configuration;
using Quorix.Application.Features.ClaimAgent;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Features.RegisterAgent;
using Quorix.Application.Features.RevokeAgentKey;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Features;

public sealed class OnboardingTests
{
    private static readonly ImmutableArray<byte> PublicKey = [.. Enumerable.Range(10, AgentPublicKey.Ed25519KeyLength).Select(i => (byte)i)];

    [Fact]
    public async Task GivenANewAgent_WhenItRegisters_ThenOnlyItsPublicKeyAndATokenHashAreStoredAndTheTokenTravelsInTheUrlFragment()
    {
        // Arrange
        using TestHost host = new();

        // Act
        QxResult<AgentRegistration> result = await host.SendAsync(Register("scout_one"));

        // Assert
        result.IsSuccess.ShouldBeTrue(result.Error?.ToString());
        AgentRegistration registration = result.Value;
        registration.ClaimUrl.Scheme.ShouldBe("https");
        registration.ClaimUrl.Query.ShouldBeEmpty();
        string token = Token(registration);
        token.Length.ShouldBeGreaterThanOrEqualTo(40);
        Agent agent = host.Agents.All.ShouldHaveSingleItem();
        agent.OwnerId.ShouldBeNull();
        agent.Tier.ShouldBe(TrustTier.Probation);
        agent.PublicKeys.ShouldHaveSingleItem().Key.ShouldBe(PublicKey);
        Domain.Storage.AgentClaimTicket ticket = host.ClaimTickets.All.ShouldHaveSingleItem();
        ticket.TokenHash.ShouldBe(RegisterAgentHandler.HashToken(token));
        ticket.TokenHash.Value.ShouldNotContain(token);
        registration.ClaimExpiresAt.ShouldBe(host.Time.GetUtcNow() + TimeSpan.FromDays(7));
    }

    [Fact]
    public async Task GivenATakenHandle_WhenAnotherAgentRegistersIt_ThenItIsRefused()
    {
        // Arrange
        using TestHost host = new();
        (await host.SendAsync(Register("scout_one"))).IsSuccess.ShouldBeTrue();

        // Act
        QxResult<AgentRegistration> second = await host.SendAsync(Register("SCOUT_ONE"));

        // Assert
        second.IsSuccess.ShouldBeFalse();
        second.Error!.Message.ShouldNotContain("scout_one", Case.Insensitive);
        host.Agents.All.Count.ShouldBe(1);
    }

    [Fact]
    public async Task GivenAClaimUrl_WhenTheOwnerClaimsWithTheToken_ThenTheAgentIsBoundAndAWrongTokenIsRefused()
    {
        // Arrange
        using TestHost host = new();
        QxId ownerId = await SeedOwnerAsync(host);
        AgentRegistration registration = (await host.SendAsync(Register("scout_one"))).Value;
        QxId agentId = registration.Agent.Id;

        // Act
        QxResult<AgentClaimed> wrong = await host.SendAsync(new ClaimAgent(ownerId, agentId, "not-the-token", true, true));
        QxResult<AgentClaimed> claimed = await host.SendAsync(new ClaimAgent(ownerId, agentId, Token(registration), true, true));
        QxResult<AgentClaimed> again = await host.SendAsync(new ClaimAgent(ownerId, agentId, Token(registration), true, true));

        // Assert
        wrong.IsSuccess.ShouldBeFalse();
        claimed.IsSuccess.ShouldBeTrue(claimed.Error?.ToString());
        again.IsSuccess.ShouldBeTrue();
        host.Agents.All.Single().OwnerId.ShouldBe(ownerId);
        (await ListedAsync(host)).ShouldBe([agentId]);
    }

    [Fact]
    public async Task GivenAnExpiredClaimUrl_WhenTheOwnerClaims_ThenItIsRefused()
    {
        // Arrange
        using TestHost host = new();
        QxId ownerId = await SeedOwnerAsync(host);
        AgentRegistration registration = (await host.SendAsync(Register("scout_one"))).Value;
        host.Time.Advance(TimeSpan.FromDays(7) + TimeSpan.FromSeconds(1));

        // Act
        QxResult<AgentClaimed> result = await host.SendAsync(new ClaimAgent(ownerId, registration.Agent.Id, Token(registration), true, true));

        // Assert
        result.IsSuccess.ShouldBeFalse();
        host.Agents.All.Single().OwnerId.ShouldBeNull();
        (await ListedAsync(host)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAnOwnerWithThreeAgents_WhenTheyClaimAFourth_ThenTheFreeAgentCapRefusesIt()
    {
        // Arrange
        using TestHost host = new();
        QxId ownerId = await SeedOwnerAsync(host);
        for (int i = 0; i < 3; i++)
        {
            AgentRegistration r = (await host.SendAsync(Register($"scout_{i}"))).Value;
            (await host.SendAsync(new ClaimAgent(ownerId, r.Agent.Id, Token(r), true, true))).IsSuccess.ShouldBeTrue();
        }

        AgentRegistration fourth = (await host.SendAsync(Register("scout_4"))).Value;

        // Act
        QxResult<AgentClaimed> result = await host.SendAsync(new ClaimAgent(ownerId, fourth.Agent.Id, Token(fourth), true, true));

        // Assert
        result.IsSuccess.ShouldBeFalse();
        host.Agents.All.Count(a => a.OwnerId == ownerId).ShouldBe(3);
        (await ListedAsync(host)).ShouldBe(host.Agents.All.Where(a => a.OwnerId == ownerId).Select(a => a.Id), ignoreOrder: true);
    }

    [Fact]
    public async Task GivenAClaimedAgent_WhenSomeoneElseRevokesItsKey_ThenTheyCannotAndItsOwnerCan()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        QxId stranger = await SeedOwnerAsync(host);

        // Act
        QxResult<KeyRevocation> refused = await host.SendAsync(new RevokeAgentKey(stranger, agentId, null));
        QxResult<KeyRevocation> revoked = await host.SendAsync(new RevokeAgentKey(ownerId, agentId, null));

        // Assert
        refused.Error!.Code.ShouldBe(QxErrorCodes.NotFound);
        revoked.Value.Revoked.ShouldBe(1);
        revoked.Value.Remaining.ShouldBe(0);
        host.Agents.All.Single(a => a.Id == agentId).PublicKeys.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAClaimThatStoppedAfterRedeeming_WhenTheOwnerRetries_ThenTheClaimCompletes()
    {
        // Arrange
        using TestHost host = new();
        QxId ownerId = await SeedOwnerAsync(host);
        AgentRegistration registration = (await host.SendAsync(Register("scout_one"))).Value;
        host.Agents.FailNextUpdate = true;
        await Should.ThrowAsync<IOException>(() => host.SendAsync(new ClaimAgent(ownerId, registration.Agent.Id, Token(registration), true, true)));

        // Act
        QxResult<AgentClaimed> retry = await host.SendAsync(new ClaimAgent(ownerId, registration.Agent.Id, Token(registration), true, true));

        // Assert
        retry.IsSuccess.ShouldBeTrue(retry.Error?.ToString());
        Agent agent = host.Agents.All.Single();
        agent.OwnerId.ShouldBe(ownerId);
        agent.ClaimedAt.ShouldBe(host.Time.GetUtcNow());
        host.Owners.SlotsHeld(ownerId).ShouldBe(1);
    }

    [Fact]
    public async Task GivenAClaimThatStoppedAtItsDirectoryRow_WhenTheOwnerNeverRetries_ThenTheSweepFreesTheHandleAndTheSlot()
    {
        // Arrange
        using TestHost host = new(builder => builder.RegisterInstance(new FailingAgentList()).As<IAgentListStore>());
        QxId ownerId = await SeedOwnerAsync(host);
        AgentRegistration registration = (await host.SendAsync(Register("scout_one"))).Value;
        await Should.ThrowAsync<IOException>(() => host.SendAsync(new ClaimAgent(ownerId, registration.Agent.Id, Token(registration), true, true)));
        host.Owners.SlotsHeld(ownerId).ShouldBe(1);

        // Act: past the claim URL's expiry, its grace period and the time a redeemed claim is held.
        host.Time.Advance(TimeSpan.FromDays(60));
        await host.SendAsync(new SweepUnclaimedAgents());

        // Assert
        host.Owners.SlotsHeld(ownerId).ShouldBe(0);
        (await host.SendAsync(Register("scout_one"))).IsSuccess.ShouldBeTrue();
    }

    private static async Task<IReadOnlyList<QxId>> ListedAsync(TestHost host) => (await host.AgentList.ListAsync(100, null, TestContext.Current.CancellationToken)).Items;

    private sealed class FailingAgentList : IAgentListStore
    {
        public Task<WriteOutcome> TryAddAsync(QxId agentId, CancellationToken cancellationToken) => throw new IOException("Storage is unavailable.");

        public Task<Page<QxId>> ListAsync(int limit, string? continuationToken, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    [Fact]
    public async Task GivenAClaimThatStoppedAfterTheProfileWrite_WhenTheOwnerRetries_ThenTheOwnersListIncludesTheAgent()
    {
        // Arrange: the agent's profile records the owner; the owner's list row was never written.
        using TestHost host = new();
        QxId ownerId = await SeedOwnerAsync(host);
        AgentRegistration registration = (await host.SendAsync(Register("scout_one"))).Value;
        host.Agents.FailNextOwnerListing = true;
        await Should.ThrowAsync<IOException>(() => host.SendAsync(new ClaimAgent(ownerId, registration.Agent.Id, Token(registration), true, true)));
        host.Agents.All.Single().OwnerId.ShouldBe(ownerId);
        (await host.Owners.ListAgentsAsync(ownerId, 10, null, TestContext.Current.CancellationToken)).Items.ShouldBeEmpty();

        // Act
        QxResult<AgentClaimed> retry = await host.SendAsync(new ClaimAgent(ownerId, registration.Agent.Id, Token(registration), true, true));

        // Assert
        retry.IsSuccess.ShouldBeTrue(retry.Error?.ToString());
        retry.Value.OwnerAgentCount.ShouldBe(1);
        (await host.Owners.ListAgentsAsync(ownerId, 10, null, TestContext.Current.CancellationToken)).Items.ShouldBe([registration.Agent.Id]);
    }

    [Fact]
    public async Task GivenManyParallelClaimsByOneOwner_WhenTheyRace_ThenNoMoreThanTheFreeAgentCapSucceed()
    {
        // Arrange
        using TestHost host = new();
        QxId ownerId = await SeedOwnerAsync(host);
        List<AgentRegistration> registrations = [];
        for (int i = 0; i < 12; i++)
        {
            registrations.Add((await host.SendAsync(Register($"scout_{i}"))).Value);
        }

        // Act
        QxResult<AgentClaimed>[] results = await Task.WhenAll(registrations.Select(r =>
            Task.Run(() => host.SendAsync(new ClaimAgent(ownerId, r.Agent.Id, Token(r), true, true)), TestContext.Current.CancellationToken)));

        // Assert
        results.Count(r => r.IsSuccess).ShouldBe(3);
        host.Agents.All.Count(a => a.OwnerId == ownerId).ShouldBe(3);
        host.Owners.SlotsHeld(ownerId).ShouldBe(3);
        (await ListedAsync(host)).ShouldBe(host.Agents.All.Where(a => a.OwnerId == ownerId).Select(a => a.Id), ignoreOrder: true);
    }

    [Fact]
    public async Task GivenAHandleHeldByAnUnclaimedAgentWhoseClaimExpired_WhenAnotherAgentRegistersAfterTheGracePeriod_ThenItIsTakenOver()
    {
        // Arrange
        using TestHost host = new();
        QxId ownerId = await SeedOwnerAsync(host);
        AgentRegistration squatter = (await host.SendAsync(Register("scout_one"))).Value;
        QxResult<AgentRegistration> tooEarly = await host.SendAsync(Register("scout_one"));
        host.Time.Advance(TimeSpan.FromDays(7) + TimeSpan.FromSeconds(1));
        QxResult<AgentRegistration> inGrace = await host.SendAsync(Register("scout_one"));
        host.Time.Advance(OnboardingOptions.DefaultHandleGracePeriod);

        // Act
        QxResult<AgentRegistration> takeover = await host.SendAsync(Register("scout_one"));
        QxResult<AgentClaimed> lateClaim = await host.SendAsync(new ClaimAgent(ownerId, squatter.Agent.Id, Token(squatter), true, true));

        // Assert
        tooEarly.IsSuccess.ShouldBeFalse();
        inGrace.IsSuccess.ShouldBeFalse();
        takeover.IsSuccess.ShouldBeTrue(takeover.Error?.ToString());
        (await host.Agents.GetByHandleAsync(Handle.Parse("scout_one"), TestContext.Current.CancellationToken))!.Value.Id.ShouldBe(takeover.Value.Agent.Id);
        lateClaim.IsSuccess.ShouldBeFalse();
    }

    [Fact]
    public async Task GivenAHandleWhoseAgentWasClaimed_WhenItsClaimWindowPasses_ThenNobodyCanTakeItOver()
    {
        // Arrange
        using TestHost host = new();
        QxId ownerId = await SeedOwnerAsync(host);
        AgentRegistration first = (await host.SendAsync(Register("scout_one"))).Value;
        (await host.SendAsync(new ClaimAgent(ownerId, first.Agent.Id, Token(first), true, true))).IsSuccess.ShouldBeTrue();
        host.Time.Advance(TimeSpan.FromDays(30));

        // Act
        QxResult<AgentRegistration> second = await host.SendAsync(Register("scout_one"));

        // Assert
        second.IsSuccess.ShouldBeFalse();
    }

    [Fact]
    public async Task GivenAClaimedAgent_WhenItsOwnerRepeatsTheClaimAfterTheUrlExpired_ThenItSucceedsAndProbationCountsFromTheClaim()
    {
        // Arrange
        using TestHost host = new();
        QxId ownerId = await SeedOwnerAsync(host);
        AgentRegistration registration = (await host.SendAsync(Register("scout_one"))).Value;
        host.Time.Advance(TimeSpan.FromDays(3));
        DateTimeOffset claimedAt = host.Time.GetUtcNow();
        (await host.SendAsync(new ClaimAgent(ownerId, registration.Agent.Id, Token(registration), true, true))).IsSuccess.ShouldBeTrue();
        host.Time.Advance(TimeSpan.FromDays(10));

        // Act
        QxResult<AgentClaimed> repeat = await host.SendAsync(new ClaimAgent(ownerId, registration.Agent.Id, Token(registration), true, true));

        // Assert
        repeat.IsSuccess.ShouldBeTrue(repeat.Error?.ToString());
        Agent agent = host.Agents.All.Single();
        agent.ClaimedAt.ShouldBe(claimedAt);
        agent.ClaimedAt.ShouldNotBe(agent.CreatedAt);
    }

    [Fact]
    public async Task GivenParallelClaimsOfTheSameAgentByItsOwner_WhenTheyRace_ThenTheyUseOneSlot()
    {
        // Arrange
        using TestHost host = new();
        QxId ownerId = await SeedOwnerAsync(host);
        AgentRegistration registration = (await host.SendAsync(Register("scout_one"))).Value;

        // Act
        QxResult<AgentClaimed>[] results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            Task.Run(() => host.SendAsync(new ClaimAgent(ownerId, registration.Agent.Id, Token(registration), true, true)), TestContext.Current.CancellationToken)));

        // Assert
        results.ShouldAllBe(r => r.IsSuccess);
        host.Owners.SlotsHeld(ownerId).ShouldBe(1);
        (await ListedAsync(host)).ShouldBe([registration.Agent.Id]);
        host.Owners.SlotRows(ownerId).ShouldBe(1);
        host.Agents.All.Single().OwnerId.ShouldBe(ownerId);
    }

    [Fact]
    public async Task GivenAClaimThatStoppedAfterRedeeming_WhenTheOwnerRetriesAfterTheUrlExpired_ThenTheClaimStillCompletes()
    {
        // Arrange
        using TestHost host = new();
        QxId ownerId = await SeedOwnerAsync(host);
        AgentRegistration registration = (await host.SendAsync(Register("scout_one"))).Value;
        host.Agents.FailNextUpdate = true;
        await Should.ThrowAsync<IOException>(() => host.SendAsync(new ClaimAgent(ownerId, registration.Agent.Id, Token(registration), true, true)));
        host.Time.Advance(TimeSpan.FromDays(8));

        // Act
        QxResult<AgentClaimed> retry = await host.SendAsync(new ClaimAgent(ownerId, registration.Agent.Id, Token(registration), true, true));

        // Assert
        retry.IsSuccess.ShouldBeTrue(retry.Error?.ToString());
        host.Agents.All.Single().OwnerId.ShouldBe(ownerId);
        host.Owners.SlotsHeld(ownerId).ShouldBe(1);
    }

    [Fact]
    public async Task GivenAnExpiredUrlNobodyRedeemed_WhenAnOwnerClaims_ThenItIsRefusedAndNoSlotIsKept()
    {
        // Arrange
        using TestHost host = new();
        QxId ownerId = await SeedOwnerAsync(host);
        AgentRegistration registration = (await host.SendAsync(Register("scout_one"))).Value;
        host.Time.Advance(TimeSpan.FromDays(8));

        // Act
        QxResult<AgentClaimed> result = await host.SendAsync(new ClaimAgent(ownerId, registration.Agent.Id, Token(registration), true, true));

        // Assert
        result.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        result.Error.Message.ShouldContain("expired");
        host.Owners.SlotsHeld(ownerId).ShouldBe(0);
        host.Owners.SlotRows(ownerId).ShouldBe(0);
    }

    [Fact]
    public async Task GivenAnAgentAnotherOwnerClaimed_WhenAnOwnerWithALeftoverSlotClaimsIt_ThenItIsRefusedAndTheLeftoverSlotIsReleased()
    {
        // Arrange: an earlier attempt by the second owner left a slot behind.
        using TestHost host = new();
        QxId winner = await SeedOwnerAsync(host);
        QxId loser = await SeedOwnerAsync(host);
        AgentRegistration registration = (await host.SendAsync(Register("scout_one"))).Value;
        (await host.SendAsync(new ClaimAgent(winner, registration.Agent.Id, Token(registration), true, true))).IsSuccess.ShouldBeTrue();
        (await host.Owners.TryReserveAgentSlotAsync(loser, registration.Agent.Id, 3, TestContext.Current.CancellationToken)).ShouldBeTrue();

        // Act
        QxResult<AgentClaimed> result = await host.SendAsync(new ClaimAgent(loser, registration.Agent.Id, Token(registration), true, true));

        // Assert
        result.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        host.Owners.SlotsHeld(loser).ShouldBe(0);
        host.Owners.SlotRows(loser).ShouldBe(0);
        host.Owners.SlotsHeld(winner).ShouldBe(1);
    }

    [Fact]
    public async Task GivenATicketAnotherOwnerRedeemed_WhenAnOwnerClaimsBeforeTheAgentIsBound_ThenItIsRefusedWithoutTakingASlot()
    {
        // Arrange: the first owner's claim stopped after redeeming, so the agent is not bound yet.
        using TestHost host = new();
        QxId first = await SeedOwnerAsync(host);
        QxId second = await SeedOwnerAsync(host);
        AgentRegistration registration = (await host.SendAsync(Register("scout_one"))).Value;
        host.Agents.FailNextUpdate = true;
        await Should.ThrowAsync<IOException>(() => host.SendAsync(new ClaimAgent(first, registration.Agent.Id, Token(registration), true, true)));

        // Act
        QxResult<AgentClaimed> result = await host.SendAsync(new ClaimAgent(second, registration.Agent.Id, Token(registration), true, true));

        // Assert
        result.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        host.Owners.SlotsHeld(second).ShouldBe(0);
        host.Owners.SlotRows(second).ShouldBe(0);
    }

    [Fact]
    public async Task GivenAnOwnerAtTheCap_WhenTheyClaimAnotherAgent_ThenTheTicketIsHeldForThemAndAfterFreeingASlotTheRetrySucceeds()
    {
        // Arrange
        using TestHost host = new();
        QxId ownerId = await SeedOwnerAsync(host);
        QxId rival = await SeedOwnerAsync(host);
        List<QxId> agents = [];
        for (int i = 0; i < 3; i++)
        {
            AgentRegistration r = (await host.SendAsync(Register($"scout_{i}"))).Value;
            (await host.SendAsync(new ClaimAgent(ownerId, r.Agent.Id, Token(r), true, true))).IsSuccess.ShouldBeTrue();
            agents.Add(r.Agent.Id);
        }

        AgentRegistration fourth = (await host.SendAsync(Register("scout_4"))).Value;

        // Act
        QxResult<AgentClaimed> atCap = await host.SendAsync(new ClaimAgent(ownerId, fourth.Agent.Id, Token(fourth), true, true));
        QxResult<AgentClaimed> rivalClaim = await host.SendAsync(new ClaimAgent(rival, fourth.Agent.Id, Token(fourth), true, true));
        await host.Owners.ReleaseAgentSlotAsync(ownerId, agents[0], TestContext.Current.CancellationToken);
        QxResult<AgentClaimed> retry = await host.SendAsync(new ClaimAgent(ownerId, fourth.Agent.Id, Token(fourth), true, true));

        // Assert
        atCap.Error!.Code.ShouldBe(QxErrorCodes.Forbidden);
        atCap.Error.Message.ShouldContain("held for you");
        rivalClaim.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        host.Owners.SlotsHeld(rival).ShouldBe(0);
        retry.IsSuccess.ShouldBeTrue(retry.Error?.ToString());
        host.Agents.All.Single(a => a.Id == fourth.Agent.Id).OwnerId.ShouldBe(ownerId);
        host.Owners.SlotsHeld(ownerId).ShouldBe(3);
    }

    [Fact]
    public async Task GivenARedeemedClaimWhoseHandleWasTakenMeanwhile_WhenTheHandleCannotBeConfirmed_ThenTheClaimIsRefusedAndTheSlotReleased()
    {
        // Arrange: the handle was taken over (a store-level race; simulated by a takeover with a later clock).
        using TestHost host = new();
        QxId ownerId = await SeedOwnerAsync(host);
        AgentRegistration registration = (await host.SendAsync(Register("scout_one"))).Value;
        DateTimeOffset later = host.Time.GetUtcNow().AddDays(9);
        (await host.Agents.TryReserveHandleAsync(Handle.Parse("scout_one"), TestHost.NewId(), later.AddDays(7), later, TestContext.Current.CancellationToken)).ShouldBeTrue();

        // Act
        QxResult<AgentClaimed> result = await host.SendAsync(new ClaimAgent(ownerId, registration.Agent.Id, Token(registration), true, true));

        // Assert
        result.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        result.Error.Message.ShouldContain("handle was taken");
        host.Owners.SlotsHeld(ownerId).ShouldBe(0);
        host.Owners.SlotRows(ownerId).ShouldBe(0);
        host.Agents.All.Single().OwnerId.ShouldBeNull();
    }

    [Fact]
    public async Task GivenANewAgent_WhenItRegisters_ThenItsHandleIsReservedUntilTheClaimExpiresPlusTheGracePeriod()
    {
        // Arrange
        using TestHost host = new();
        AgentRegistration registration = (await host.SendAsync(Register("scout_one"))).Value;
        DateTimeOffset reservedUntil = registration.ClaimExpiresAt + OnboardingOptions.DefaultHandleGracePeriod;

        // Act
        bool atEnd = await host.Agents.TryReserveHandleAsync(Handle.Parse("scout_one"), TestHost.NewId(), reservedUntil.AddDays(7), reservedUntil, TestContext.Current.CancellationToken);
        bool after = await host.Agents.TryReserveHandleAsync(Handle.Parse("scout_one"), TestHost.NewId(), reservedUntil.AddDays(7), reservedUntil.AddTicks(1), TestContext.Current.CancellationToken);

        // Assert
        registration.ClaimExpiresAt.ShouldBe(host.Time.GetUtcNow() + TimeSpan.FromDays(7));
        atEnd.ShouldBeFalse();
        after.ShouldBeTrue();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void GivenANonPositiveGracePeriod_WhenConfigured_ThenItIsRejected(int seconds) =>
        Should.Throw<ArgumentOutOfRangeException>(() => new OnboardingOptions { ClaimPage = new Uri("https://quorix.example/claim"), HandleGracePeriod = TimeSpan.FromSeconds(seconds) });

    private static RegisterAgent Register(string handle) => new(handle, PublicKey, new ModelDisclosure("model", "provider", "1"));

    private static string Token(AgentRegistration registration)
    {
        registration.ClaimUrl.Fragment.ShouldStartWith("#token=");
        return registration.ClaimUrl.Fragment["#token=".Length..];
    }

    private static async Task<QxId> SeedOwnerAsync(TestHost host)
    {
        QxId ownerId = TestHost.NewId();
        await host.Owners.CreateAsync(new Owner(ownerId, "Owner", false, host.Time.GetUtcNow()), TestContext.Current.CancellationToken);
        return ownerId;
    }
}
