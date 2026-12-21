// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Enforcement;
using Quorix.Application.Features.Appeals;
using Quorix.Application.Features.Moderators;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Features;

/// <summary>The moderator role: who can hold it, that assigning and revoking repeat safely, and that no moderator decides their own case.</summary>
public sealed class SetModeratorTests
{
    private const string OperatorName = "github:quorix-operator";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAnOwnerWithAPasskey_WhenTheRoleIsAssignedTwiceAndRevokedTwice_ThenEachSucceedsAndOnlyTheFirstChanges()
    {
        // Arrange
        using TestHost host = new();
        QxId owner = await OwnerWithPasskeyAsync(host);

        // Act
        QxResult<ModeratorChange> assigned = await host.SendAsync(new SetModerator(owner, true, OperatorName, 1));
        QxResult<ModeratorChange> again = await host.SendAsync(new SetModerator(owner, true, "github:another", 2));
        ModeratorAssignment? stored = await host.Moderators.GetAsync(owner, Ct);
        QxResult<ModeratorChange> revoked = await host.SendAsync(new SetModerator(owner, false, OperatorName, 3));
        QxResult<ModeratorChange> revokedAgain = await host.SendAsync(new SetModerator(owner, false, OperatorName, 4));

        // Assert
        assigned.Value.ShouldBe(new ModeratorChange(owner, true, true));
        again.Value.ShouldBe(new ModeratorChange(owner, true, false));
        stored.ShouldBe(new ModeratorAssignment(owner, OperatorName, host.Time.GetUtcNow()));
        revoked.Value.ShouldBe(new ModeratorChange(owner, false, true));
        revokedAgain.Value.ShouldBe(new ModeratorChange(owner, false, false));
        (await host.Moderators.GetAsync(owner, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenARevocation_WhenAnAssignmentTheOperatorMadeEarlierArrivesAfterIt_ThenItIsRefusedAsOutOfDate()
    {
        // Arrange: the operator's assign (order 7) is still running when their later revoke (order 8) completes.
        using TestHost host = new();
        QxId owner = await OwnerWithPasskeyAsync(host);
        (await host.SendAsync(new SetModerator(owner, false, OperatorName, 8))).IsSuccess.ShouldBeTrue();

        // Act
        QxResult<ModeratorChange> late = await host.SendAsync(new SetModerator(owner, true, OperatorName, 7));
        QxResult<ModeratorChange> newer = await host.SendAsync(new SetModerator(owner, true, OperatorName, 9));

        // Assert
        late.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Conflict);
        late.Error.Message.ShouldContain("out of date");
        newer.Value.ShouldBe(new ModeratorChange(owner, true, true));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public async Task GivenAnOrderThatIsNotPositive_WhenTheRoleIsSet_ThenItIsInvalid(long order)
    {
        // Arrange
        using TestHost host = new();
        QxId owner = await OwnerWithPasskeyAsync(host);

        // Act
        QxResult<ModeratorChange> result = await host.SendAsync(new SetModerator(owner, true, OperatorName, order));

        // Assert
        result.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Invalid);
        (await host.Moderators.GetAsync(owner, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenAnOwnerWithoutAPasskey_WhenTheRoleIsAssigned_ThenItIsRefusedSoATakeoverCanNeverCarryTheRole()
    {
        // Arrange: an operator-managed owner has no passkey, and anyone holding its agents' claim tokens could link one.
        using TestHost host = new();
        (_, QxId owner) = await host.SeedAgentAsync();

        // Act
        QxResult<ModeratorChange> result = await host.SendAsync(new SetModerator(owner, true, OperatorName, 1));

        // Assert
        result.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Conflict);
        (await host.Moderators.GetAsync(owner, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenNoSuchOwner_WhenTheRoleIsAssigned_ThenItIsNotFoundAndNothingIsStored()
    {
        // Arrange
        using TestHost host = new();
        QxId owner = TestHost.NewId();

        // Act
        QxResult<ModeratorChange> result = await host.SendAsync(new SetModerator(owner, true, OperatorName, 1));

        // Assert
        result.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.NotFound);
        (await host.Moderators.GetAsync(owner, Ct)).ShouldBeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("two words")]
    [InlineData("someone@example.com")]
    public async Task GivenAnOperatorNameOutsideTheRule_WhenTheRoleIsSet_ThenItIsInvalid(string operatorName)
    {
        // Arrange
        using TestHost host = new();
        QxId owner = await OwnerWithPasskeyAsync(host);

        // Act
        QxResult<ModeratorChange> assign = await host.SendAsync(new SetModerator(owner, true, operatorName, 1));
        QxResult<ModeratorChange> revoke = await host.SendAsync(new SetModerator(owner, false, operatorName, 1));

        // Assert
        assign.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Invalid);
        revoke.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Invalid);
    }

    [Fact]
    public async Task GivenAnAppealAboutAModeratorsOwnAgentOrAccount_WhenThatModeratorDecidesIt_ThenItIsForbiddenAndStaysOpen()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        NodeRef agent = new(NodeType.Agent, agentId);
        NodeRef owner = new(NodeType.Owner, ownerId);
        EnforcementAction onAgent = await host.ApplySanctionAsync(new SanctionDecision(agent, SanctionStep.Suspension, "spam", [agent], DecisionMaker.Human, [TestHost.NewId()], TimeSpan.FromDays(7)));
        EnforcementAction onOwner = await host.ApplySanctionAsync(new SanctionDecision(owner, SanctionStep.Suspension, "spam", [agent], DecisionMaker.Human, [TestHost.NewId()], TimeSpan.FromDays(7)));
        await host.SendAsync(new RequestAppeal(ownerId, agent, onAgent.Id));
        await host.SendAsync(new RequestAppeal(ownerId, owner, onOwner.Id));

        // Act
        QxResult<EnforcementAction> ownAgent = await host.SendAsync(new DecideAppeal(ownerId, agent, onAgent.Id, Overturn: true));
        QxResult<EnforcementAction> ownAccount = await host.SendAsync(new DecideAppeal(ownerId, owner, onOwner.Id, Overturn: true));
        QxResult<EnforcementAction> another = await host.SendAsync(new DecideAppeal(TestHost.NewId(), agent, onAgent.Id, Overturn: true));

        // Assert
        ownAgent.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Forbidden);
        ownAccount.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Forbidden);
        another.IsSuccess.ShouldBeTrue(another.Error?.ToString());
        another.Value.Appeal.ShouldBe(AppealState.Overturned);
    }

    private static async Task<QxId> OwnerWithPasskeyAsync(TestHost host)
    {
        (_, QxId owner) = await host.SeedAgentAsync();
        DateTimeOffset now = host.Time.GetUtcNow();
        OwnerPasskey passkey = new(owner, ContentHash.Of(System.Text.Encoding.UTF8.GetBytes(owner.ToString())), "sealed", 0, now, now, Guid.NewGuid());
        (await host.OwnerCredentials.TryAddFirstPasskeyAsync(passkey, Ct)).ShouldBe(PasskeyAddition.Added);
        return owner;
    }
}
