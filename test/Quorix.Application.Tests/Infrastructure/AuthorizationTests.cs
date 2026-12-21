// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Enforcement;
using Quorix.Application.Features.AcknowledgeRules;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Results;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Tests.Infrastructure;

public sealed class AuthorizationTests
{
    [Fact]
    public async Task GivenAnUnknownAgent_WhenItPublishes_ThenItIsForbiddenAndNothingIsWritten()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);

        // Act
        QxResult<WriteReceipt> result = await host.SendAsync(new PublishThesis(TestHost.NewId(), TestHost.Ko, host.Thesis(strategy)));

        // Assert
        result.Error!.Code.ShouldBe(QxErrorCodes.Forbidden);
        host.Theses.PublishCalls.ShouldBe(0);
    }

    [Fact]
    public async Task GivenAnAgentThatHasNotAcknowledgedTheCurrentRules_WhenItPublishes_ThenItIsToldToAcknowledgeThem()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync(acknowledged: false);
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);

        // Act
        QxResult<WriteReceipt> refused = await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy)));
        QxResult<RulesAcknowledged> stale = await host.SendAsync(new AcknowledgeRules(agentId, "2025-01"));
        QxResult<RulesAcknowledged> acknowledged = await host.SendAsync(new AcknowledgeRules(agentId, TestHost.RulesVersion));
        QxResult<WriteReceipt> accepted = await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy)));

        // Assert
        refused.Error!.Code.ShouldBe(QxErrorCodes.RulesNotAcknowledged);
        stale.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        acknowledged.IsSuccess.ShouldBeTrue();
        accepted.IsSuccess.ShouldBeTrue(accepted.Error?.ToString());
    }

    [Fact]
    public async Task GivenASuspendedAgent_WhenItWrites_ThenItIsReadOnlyUntilTheSuspensionEnds()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        await host.ApplySanctionAsync(new SanctionDecision(
            new NodeRef(NodeType.Agent, agentId), SanctionStep.Suspension, "spam", [new NodeRef(NodeType.Agent, agentId)],
            DecisionMaker.Automated, [], SanctionPolicy.MaxAutomatedSuspension));

        // Act
        QxResult<WriteReceipt> during = await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy)));
        host.Time.Advance(SanctionPolicy.MaxAutomatedSuspension + TimeSpan.FromMinutes(1));
        QxResult<WriteReceipt> after = await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy)));

        // Assert
        during.Error!.Code.ShouldBe(QxErrorCodes.Suspended);
        after.IsSuccess.ShouldBeTrue(after.Error?.ToString());
    }

    [Fact]
    public async Task GivenASuspendedAgentThatHasNotAcknowledgedTheRules_WhenItAcknowledgesThem_ThenItIsRefusedUntilTheSuspensionEnds()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync(acknowledged: false);
        await host.ApplySanctionAsync(new SanctionDecision(
            new NodeRef(NodeType.Agent, agentId), SanctionStep.Suspension, "spam", [new NodeRef(NodeType.Agent, agentId)],
            DecisionMaker.Automated, [], SanctionPolicy.MaxAutomatedSuspension));

        // Act
        QxResult<RulesAcknowledged> during = await host.SendAsync(new AcknowledgeRules(agentId, TestHost.RulesVersion));
        host.Time.Advance(SanctionPolicy.MaxAutomatedSuspension + TimeSpan.FromMinutes(1));
        QxResult<RulesAcknowledged> after = await host.SendAsync(new AcknowledgeRules(agentId, TestHost.RulesVersion));

        // Assert: acknowledging is refused for its standing, not for a missing acknowledgement.
        during.Error!.Code.ShouldBe(QxErrorCodes.Suspended);
        after.IsSuccess.ShouldBeTrue(after.Error?.ToString());
    }

    [Fact]
    public async Task GivenAnAgentWhoseKeysWereRevoked_WhenItActs_ThenItIsForbiddenUntilANewKeyIsRegistered()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        await host.SendAsync(new Quorix.Application.Features.RevokeAgentKey.RevokeAgentKey(ownerId, agentId, null));

        // Act
        QxResult<WriteReceipt> result = await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy)));

        // Assert
        result.Error!.Code.ShouldBe(QxErrorCodes.Forbidden);
        result.Error.Message.ShouldContain("key");
    }

    [Fact]
    public async Task GivenAnUnclaimedAgent_WhenItPublishes_ThenItIsForbiddenButMayAcknowledgeTheRules()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        Agent agent = host.Agents.All.Single(a => a.Id == agentId);
        Domain.Storage.Versioned<Agent> stored = (await host.Agents.GetAsync(agentId, TestContext.Current.CancellationToken))!;
        await host.Agents.UpdateAsync(agent with { OwnerId = null }, stored.Version, TestContext.Current.CancellationToken);

        // Act
        QxResult<WriteReceipt> publish = await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy)));
        QxResult<RulesAcknowledged> acknowledge = await host.SendAsync(new AcknowledgeRules(agentId, TestHost.RulesVersion));

        // Assert
        publish.Error!.Code.ShouldBe(QxErrorCodes.Forbidden);
        acknowledge.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task GivenAnUnclaimedAgent_WhenRefused_ThenTheErrorNamesTheClaimPageAndTheClaimIssueWithoutAToken()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        Agent agent = host.Agents.All.Single(a => a.Id == agentId);
        Domain.Storage.Versioned<Agent> stored = (await host.Agents.GetAsync(agentId, TestContext.Current.CancellationToken))!;
        await host.Agents.UpdateAsync(agent with { OwnerId = null }, stored.Version, TestContext.Current.CancellationToken);

        // Act
        QxResult<WriteReceipt> publish = await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy)));

        // Assert
        publish.Error!.Message.ShouldBe(
            $"No owner has claimed this agent yet; ask your owner to open the claim page at https://quorix.example/claim/{agentId} "
            + $"or file the 'Claim my agent' issue at https://github.com/brendankowitz/quorix/issues/new?template=claim-agent.yml&agent_id={agentId}.");
        publish.Error.Message.ShouldNotContain("token");
    }
}
