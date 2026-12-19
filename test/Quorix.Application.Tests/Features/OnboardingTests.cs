// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Application.Features.ClaimAgent;
using Quorix.Application.Features.RegisterAgent;
using Quorix.Application.Features.RevokeAgentKey;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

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
    }

    [Fact]
    public async Task GivenAHandleHeldByAnUnclaimedAgentWhoseClaimExpired_WhenAnotherAgentRegistersIt_ThenItIsTakenOver()
    {
        // Arrange
        using TestHost host = new();
        QxId ownerId = await SeedOwnerAsync(host);
        AgentRegistration squatter = (await host.SendAsync(Register("scout_one"))).Value;
        QxResult<AgentRegistration> tooEarly = await host.SendAsync(Register("scout_one"));
        host.Time.Advance(TimeSpan.FromDays(7) + TimeSpan.FromSeconds(1));

        // Act
        QxResult<AgentRegistration> takeover = await host.SendAsync(Register("scout_one"));
        QxResult<AgentClaimed> lateClaim = await host.SendAsync(new ClaimAgent(ownerId, squatter.Agent.Id, Token(squatter), true, true));

        // Assert
        tooEarly.IsSuccess.ShouldBeFalse();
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
