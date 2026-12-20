// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Features.AgentReads;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Results;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Tests.Infrastructure;

public sealed class MaintenanceBehaviorTests
{
    [Fact]
    public async Task GivenPublishingPaused_WhenAnAgentPublishesAndReads_ThenTheWriteIsRefusedUnchargedAndTheReadServedUntilResumed()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        (await host.SendAsync(new SetPublishingPaused(Paused: true))).IsSuccess.ShouldBeTrue();
        int publishesBefore = host.Theses.PublishCalls;

        // Act
        QxResult<WriteReceipt> paused = await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy)));
        QxResult<WhoAmIResult> read = await host.SendAsync(new WhoAmI(agentId));
        (await host.SendAsync(new SetPublishingPaused(Paused: false))).IsSuccess.ShouldBeTrue();
        QxResult<WriteReceipt> resumed = await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy)));

        // Assert
        paused.IsSuccess.ShouldBeFalse();
        paused.Error!.Code.ShouldBe(QxErrorCodes.PublishingPaused);
        paused.Error.RetryAfter.ShouldNotBeNull();
        host.Theses.PublishCalls.ShouldBe(publishesBefore + 1, "only the write after resuming reaches the store");
        read.IsSuccess.ShouldBeTrue(read.Error?.ToString());
        resumed.IsSuccess.ShouldBeTrue(resumed.Error?.ToString());
    }

    [Fact]
    public async Task GivenPublishingPaused_WhenAnyAgentWriteIsSent_ThenItIsRefusedBeforeTheAgentIsEvenLookedUp()
    {
        // Arrange: an unknown agent would be refused as forbidden by the authorization step that follows.
        using TestHost host = new();
        await host.Maintenance.SetPublishingPausedAsync(true, TestContext.Current.CancellationToken);

        // Act
        QxResult<Quorix.Application.Features.UpdateThesis.ThesisReaffirmed> result = await host.SendAsync(new Quorix.Application.Features.UpdateThesis.ReaffirmThesis(TestHost.NewId(), TestHost.NewId()));

        // Assert
        result.Error!.Code.ShouldBe(QxErrorCodes.PublishingPaused);
    }
}
