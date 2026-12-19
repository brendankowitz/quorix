// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Application.Configuration;
using Quorix.Application.Features.ClaimAgent;
using Quorix.Application.Features.OperatorClaimAgent;
using Quorix.Application.Features.RegisterAgent;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Features;

/// <summary>
/// The operator's claim (<see cref="OperatorClaimAgent"/>): the same rules as the owner's claim through the shared
/// <see cref="AgentClaimer"/>, without the token, for an owner found or created from the label.
/// </summary>
public sealed class OperatorClaimTests
{
    private const string OperatorName = "github:quorix-operator";

    private static readonly ImmutableArray<byte> PublicKey = [.. Enumerable.Range(10, AgentPublicKey.Ed25519KeyLength).Select(i => (byte)i)];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenARegisteredAgent_WhenTheOperatorClaimsItForANewLabel_ThenTheOwnerIsCreatedTheAgentBoundAndTheRedemptionRecordsTheOperator()
    {
        // Arrange
        using TestHost host = new();
        QxId agentId = await RegisterAsync(host, "scout_one");

        // Act
        QxResult<OperatorAgentClaimed> result = await host.SendAsync(Claim(agentId, "Acme Research"));

        // Assert
        result.IsSuccess.ShouldBeTrue(result.Error?.ToString());
        OperatorAgentClaimed claimed = result.Value;
        claimed.OwnerCreated.ShouldBeTrue();
        claimed.Claim.Handle.ShouldBe(Handle.Parse("scout_one"));
        claimed.Claim.OwnerAgentCount.ShouldBe(1);
        Owner owner = (await host.Owners.GetAsync(claimed.OwnerId, Ct)).ShouldNotBeNull().Value;
        (owner.DisplayName, owner.IdentityVerified).ShouldBe(("Acme Research", false));
        host.Agents.All.Single().OwnerId.ShouldBe(claimed.OwnerId);
        AgentClaimRedemption redemption = (await host.ClaimTickets.GetRedemptionAsync(agentId, Ct)).ShouldNotBeNull();
        (redemption.OwnerId, redemption.Method, redemption.OperatorName, redemption.RedeemedAt).ShouldBe((claimed.OwnerId, ClaimMethod.Operator, OperatorName, host.Time.GetUtcNow()));
        host.Owners.SlotsHeld(claimed.OwnerId).ShouldBe(1);
    }

    [Fact]
    public async Task GivenTheSameLabelInAnotherCase_WhenTheOperatorClaimsASecondAgent_ThenBothBelongToOneOwner()
    {
        // Arrange
        using TestHost host = new();
        QxId first = await RegisterAsync(host, "scout_one");
        QxId second = await RegisterAsync(host, "scout_two");
        OperatorAgentClaimed one = (await host.SendAsync(Claim(first, "Acme Research"))).Value;

        // Act
        QxResult<OperatorAgentClaimed> two = await host.SendAsync(Claim(second, "  acme   RESEARCH "));
        QxResult<OperatorAgentClaimed> other = await host.SendAsync(Claim(await RegisterAsync(host, "scout_three"), "Other Lab"));

        // Assert
        two.IsSuccess.ShouldBeTrue(two.Error?.ToString());
        two.Value.OwnerId.ShouldBe(one.OwnerId);
        two.Value.OwnerCreated.ShouldBeFalse();
        two.Value.Claim.OwnerAgentCount.ShouldBe(2);
        other.Value.OwnerId.ShouldNotBe(one.OwnerId);
        (await host.Owners.GetAsync(one.OwnerId, Ct)).ShouldNotBeNull().Value.DisplayName.ShouldBe("Acme Research");
    }

    [Fact]
    public async Task GivenAClaimedAgent_WhenTheOperatorRepeatsTheClaim_ThenItSucceedsWithoutASecondSlotOrANewRecord()
    {
        // Arrange
        using TestHost host = new();
        QxId agentId = await RegisterAsync(host, "scout_one");
        OperatorAgentClaimed first = (await host.SendAsync(Claim(agentId, "Acme Research"))).Value;
        AgentClaimRedemption recorded = (await host.ClaimTickets.GetRedemptionAsync(agentId, Ct))!;
        host.Time.Advance(TimeSpan.FromDays(30));

        // Act
        QxResult<OperatorAgentClaimed> again = await host.SendAsync(Claim(agentId, "Acme Research", "github:another-operator"));

        // Assert
        again.IsSuccess.ShouldBeTrue(again.Error?.ToString());
        again.Value.OwnerId.ShouldBe(first.OwnerId);
        host.Owners.SlotsHeld(first.OwnerId).ShouldBe(1);
        (await host.ClaimTickets.GetRedemptionAsync(agentId, Ct)).ShouldBe(recorded);
    }

    [Fact]
    public async Task GivenAnOperatorClaimThatStoppedAfterRedeeming_WhenRetriedAfterTheUrlExpired_ThenItCompletes()
    {
        // Arrange
        using TestHost host = new();
        QxId agentId = await RegisterAsync(host, "scout_one");
        host.Agents.FailNextUpdate = true;
        await Should.ThrowAsync<IOException>(() => host.SendAsync(Claim(agentId, "Acme Research")));
        host.Time.Advance(TimeSpan.FromDays(8));

        // Act
        QxResult<OperatorAgentClaimed> retry = await host.SendAsync(Claim(agentId, "Acme Research"));

        // Assert
        retry.IsSuccess.ShouldBeTrue(retry.Error?.ToString());
        host.Agents.All.Single().OwnerId.ShouldBe(retry.Value.OwnerId);
        host.Owners.SlotsHeld(retry.Value.OwnerId).ShouldBe(1);
    }

    [Fact]
    public async Task GivenAnExpiredTicketNobodyRedeemed_WhenTheOperatorClaims_ThenItIsRefusedAndNoSlotIsKept()
    {
        // Arrange
        using TestHost host = new();
        QxId agentId = await RegisterAsync(host, "scout_one");
        host.Time.Advance(TimeSpan.FromDays(7) + TimeSpan.FromSeconds(1));

        // Act
        QxResult<OperatorAgentClaimed> result = await host.SendAsync(Claim(agentId, "Acme Research"));

        // Assert
        result.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        result.Error.Message.ShouldContain("expired");
        host.Agents.All.Single().OwnerId.ShouldBeNull();
        (await host.ClaimTickets.GetRedemptionAsync(agentId, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenATicketAnOwnerAlreadyRedeemed_WhenTheOperatorClaimsForAnotherOwner_ThenItIsRefusedWithoutTakingASlot()
    {
        // Arrange: a signed-in owner's claim stopped after redeeming, so the agent is not bound yet.
        using TestHost host = new();
        QxId ownerId = await SeedOwnerAsync(host);
        AgentRegistration registration = (await host.SendAsync(Register("scout_one"))).Value;
        host.Agents.FailNextUpdate = true;
        await Should.ThrowAsync<IOException>(() => host.SendAsync(new ClaimAgent(ownerId, registration.Agent.Id, Token(registration), true, true)));

        // Act
        QxResult<OperatorAgentClaimed> result = await host.SendAsync(Claim(registration.Agent.Id, "Acme Research"));

        // Assert
        result.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        (await host.ClaimTickets.GetRedemptionAsync(registration.Agent.Id, Ct)).ShouldNotBeNull().Method.ShouldBe(ClaimMethod.Owner);
        host.Agents.All.Single().OwnerId.ShouldBeNull();
    }

    [Fact]
    public async Task GivenAnAgentBoundToAnotherOwner_WhenTheOperatorClaimsIt_ThenItIsRefused()
    {
        // Arrange
        using TestHost host = new();
        QxId ownerId = await SeedOwnerAsync(host);
        AgentRegistration registration = (await host.SendAsync(Register("scout_one"))).Value;
        (await host.SendAsync(new ClaimAgent(ownerId, registration.Agent.Id, Token(registration), true, true))).IsSuccess.ShouldBeTrue();

        // Act
        QxResult<OperatorAgentClaimed> result = await host.SendAsync(Claim(registration.Agent.Id, "Acme Research"));

        // Assert
        result.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        host.Agents.All.Single().OwnerId.ShouldBe(ownerId);
    }

    [Fact]
    public async Task GivenABannedOperatorOwner_WhenTheOperatorClaimsAnotherAgentForIt_ThenItIsRefused()
    {
        // Arrange
        using TestHost host = new();
        OperatorAgentClaimed first = (await host.SendAsync(Claim(await RegisterAsync(host, "scout_one"), "Acme Research"))).Value;
        await host.Enforcement.AppendAsync(new EnforcementAction(TestHost.NewId(), new NodeRef(NodeType.Owner, first.OwnerId), SanctionStep.OwnerBan, "fund_extraction", [], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], host.Time.GetUtcNow(), null, AppealState.None, null), Ct);
        QxId second = await RegisterAsync(host, "scout_two");

        // Act
        QxResult<OperatorAgentClaimed> result = await host.SendAsync(Claim(second, "acme research"));

        // Assert
        result.Error!.Code.ShouldBe(QxErrorCodes.Banned);
        host.Agents.All.Single(a => a.Id == second).OwnerId.ShouldBeNull();
        (await host.ClaimTickets.GetRedemptionAsync(second, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenAnOperatorOwnerAtTheFreeAgentCap_WhenTheOperatorClaimsAnother_ThenItIsRefusedAndTheCapHolds()
    {
        // Arrange
        using TestHost host = new();
        int cap = new OnboardingOptions { ClaimPage = new Uri("https://quorix.example/claim") }.FreeAgentsPerOwner;
        QxId ownerId = default;
        for (int i = 0; i < cap; i++)
        {
            ownerId = (await host.SendAsync(Claim(await RegisterAsync(host, $"scout_{i}"), "Acme Research"))).Value.OwnerId;
        }

        QxId extra = await RegisterAsync(host, "scout_extra");

        // Act
        QxResult<OperatorAgentClaimed> result = await host.SendAsync(Claim(extra, "Acme Research"));

        // Assert
        result.Error!.Code.ShouldBe(QxErrorCodes.Forbidden);
        host.Owners.SlotsHeld(ownerId).ShouldBe(cap);
        host.Agents.All.Count(a => a.OwnerId == ownerId).ShouldBe(cap);
    }

    [Fact]
    public async Task GivenAnUnknownAgent_WhenTheOperatorClaimsIt_ThenItIsNotFoundAndNoSlotIsTaken()
    {
        // Arrange
        using TestHost host = new();

        // Act
        QxResult<OperatorAgentClaimed> result = await host.SendAsync(Claim(TestHost.NewId(), "Acme Research"));

        // Assert
        result.Error!.Code.ShouldBe(QxErrorCodes.NotFound);
        result.Error.Message.ShouldContain("agent ID");
    }

    [Theory]
    [InlineData("", true, true)]
    [InlineData("has space", true, true)]
    [InlineData("someone@example.com", true, true)]
    [InlineData(OperatorName, false, true)]
    [InlineData(OperatorName, true, false)]
    public async Task GivenAMissingAcknowledgementOrAnInvalidOperatorName_WhenTheOperatorClaims_ThenItIsInvalidAndNothingIsWritten(string operatorName, bool terms, bool disclosure)
    {
        // Arrange
        using TestHost host = new();
        QxId agentId = await RegisterAsync(host, "scout_one");

        // Act
        QxResult<OperatorAgentClaimed> result = await host.SendAsync(new OperatorClaimAgent(agentId, Label("Acme Research"), operatorName, terms, disclosure));

        // Assert
        result.Error!.Code.ShouldBe(QxErrorCodes.Invalid);
        (await host.ClaimTickets.GetRedemptionAsync(agentId, Ct)).ShouldBeNull();
        host.Agents.All.Single().OwnerId.ShouldBeNull();
    }

    [Fact]
    public async Task GivenAWrongToken_WhenTheOwnerPathClaims_ThenItIsRefusedAndTheRightTokenRecordsAnOwnerRedemption()
    {
        // Arrange: the refactor must not let the owner path skip the token check the operator path skips.
        using TestHost host = new();
        QxId ownerId = await SeedOwnerAsync(host);
        AgentRegistration registration = (await host.SendAsync(Register("scout_one"))).Value;

        // Act
        QxResult<AgentClaimed> wrong = await host.SendAsync(new ClaimAgent(ownerId, registration.Agent.Id, "not-the-token", true, true));
        AgentClaimRedemption? afterWrong = await host.ClaimTickets.GetRedemptionAsync(registration.Agent.Id, Ct);
        QxResult<AgentClaimed> right = await host.SendAsync(new ClaimAgent(ownerId, registration.Agent.Id, Token(registration), true, true));

        // Assert
        wrong.Error!.Code.ShouldBe(QxErrorCodes.NotFound);
        afterWrong.ShouldBeNull();
        right.IsSuccess.ShouldBeTrue(right.Error?.ToString());
        (await host.ClaimTickets.GetRedemptionAsync(registration.Agent.Id, Ct)).ShouldBe(AgentClaimRedemption.ByOwner(ownerId, host.Time.GetUtcNow()));
    }

    private static OperatorClaimAgent Claim(QxId agentId, string label, string operatorName = OperatorName) =>
        new(agentId, Label(label), operatorName, AcceptsTermsForOwner: true, ConfirmsDisclosureForOwner: true);

    private static OperatorOwnerLabel Label(string label) =>
        OperatorOwnerLabel.TryParse(label, out OperatorOwnerLabel? parsed) ? parsed : throw new ArgumentException($"Invalid label {label}.", nameof(label));

    private static RegisterAgent Register(string handle) => new(handle, PublicKey, new ModelDisclosure("model", "provider", "1"));

    private static async Task<QxId> RegisterAsync(TestHost host, string handle)
    {
        QxResult<AgentRegistration> registration = await host.SendAsync(Register(handle));
        registration.IsSuccess.ShouldBeTrue(registration.Error?.ToString());
        return registration.Value.Agent.Id;
    }

    private static string Token(AgentRegistration registration) => registration.ClaimUrl.Fragment["#token=".Length..];

    private static async Task<QxId> SeedOwnerAsync(TestHost host)
    {
        QxId ownerId = TestHost.NewId();
        await host.Owners.CreateAsync(new Owner(ownerId, "Owner", false, host.Time.GetUtcNow()), Ct);
        return ownerId;
    }
}
