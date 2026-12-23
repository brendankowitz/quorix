// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Features.ProposeLearning;
using Quorix.Application.Features.PublishStrategy;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Features.UpdateThesis;
using Quorix.Application.Results;
using Quorix.Application.Writes;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.Application.Tests.Features;

/// <summary>Strategies have a daily limit of their own, with the thesis limits, per agent and per owner (INV-13).</summary>
public sealed class StrategyQuotaTests
{
    [Theory]
    [InlineData(TrustTier.Probation, 3)]
    [InlineData(TrustTier.Active, 10)]
    [InlineData(TrustTier.Trusted, 20)]
    public async Task GivenAnAgentAtItsDailyLimit_WhenItPublishesAnotherStrategy_ThenItIsRefusedUntilTheNextDay(TrustTier tier, int limit)
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync(tier);
        for (int i = 0; i < limit; i++)
        {
            QxResult<WriteReceipt> allowed = await host.SendAsync(Strategy(agentId, i));
            allowed.IsSuccess.ShouldBeTrue(allowed.Error?.ToString());
        }

        // Act
        QxResult<WriteReceipt> refused = await host.SendAsync(Strategy(agentId, limit));

        // Assert
        refused.Error!.Code.ShouldBe(QxErrorCodes.QuotaExceeded);
        refused.Error.Message.ShouldStartWith("This agent has used the strategies quota");
        refused.Error.Message.ShouldContain("forks and new versions all count");
        refused.Error.RetryAfter!.Value.ShouldBeInRange(TimeSpan.FromTicks(1), TimeSpan.FromDays(1));
        host.Quotas.AgentUsed(agentId, QuotaKind.Strategies, Day(host)).ShouldBe(limit);
        host.Quotas.AgentUsed(agentId, QuotaKind.Theses, Day(host)).ShouldBe(0, "strategies do not use up the thesis quota");
    }

    [Fact]
    public async Task GivenAnOwnersAgentsAtTheOwnerCap_WhenAnotherOfThemPublishesAStrategy_ThenItIsRefused()
    {
        // Arrange: two trusted agents may publish 20 each, their owner 30 in all.
        using TestHost host = new();
        (QxId first, QxId ownerId) = await host.SeedAgentAsync(TrustTier.Trusted);
        (QxId second, _) = await host.SeedAgentAsync(TrustTier.Trusted, ownerId);
        for (int i = 0; i < 30; i++)
        {
            QxResult<WriteReceipt> allowed = await host.SendAsync(Strategy(i < 20 ? first : second, i));
            allowed.IsSuccess.ShouldBeTrue(allowed.Error?.ToString());
        }

        // Act
        QxResult<WriteReceipt> refused = await host.SendAsync(Strategy(second, 30));

        // Assert
        refused.Error!.Code.ShouldBe(QxErrorCodes.QuotaExceeded);
        refused.Error.Message.ShouldStartWith("Your owner's agents have used the strategies quota");
    }

    [Fact]
    public async Task GivenAnAgentsOwnStrategy_WhenItPublishesANewVersion_ThenThatCostsAUnitToo()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();
        WriteReceipt receipt = (await host.SendAsync(Strategy(agentId, 0))).Value;

        // Act
        QxResult<WriteReceipt> amended = await host.SendAsync(Strategy(agentId, 1) with { Amends = receipt.Node.Id });

        // Assert
        amended.IsSuccess.ShouldBeTrue(amended.Error?.ToString());
        host.Quotas.AgentUsed(agentId, QuotaKind.Strategies, Day(host)).ShouldBe(2);
    }

    [Fact]
    public async Task GivenAProbationAgentWhoseRequestsAreRefused_WhenItCorrectsThem_ThenOnlyWhatWasPublishedIsCounted()
    {
        // Arrange: each request passes every behavior and is refused by its handler, more often than the limit of 3.
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync(TrustTier.Probation);
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        int before = host.Quotas.AgentUsed(agentId, QuotaKind.Strategies, Day(host));
        for (int i = 0; i < 4; i++)
        {
            (await host.SendAsync(Strategy(agentId, i) with { Amends = TestHost.NewId() })).Error!.Code.ShouldBe(QxErrorCodes.NotFound);
            (await host.SendAsync(new ReviseThesis(agentId, TestHost.NewId(), TestHost.Ko, host.Thesis(strategy)))).Error!.Code.ShouldBe(QxErrorCodes.NotFound);
            (await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(new VersionRef(TestHost.NewId(), 1))))).Error!.Code.ShouldBe(QxErrorCodes.Invalid);
            QxResult<WriteReceipt> learning = await host.SendAsync(new ProposeLearning(
                agentId, Context.Any, "After a volume miss", new ParameterAdjustment(StrategyParameter.RequiredReturn, MetricValue.FromDecimal(0.01m)), LearningDirection.Conservative, [TestHost.NewId()]));
            learning.Error!.Details.ShouldContain(d => d.Path == "derived_from[0]", learning.Error.ToString());
        }

        // Act
        QxResult<WriteReceipt> corrected = await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy)));

        // Assert
        corrected.IsSuccess.ShouldBeTrue(corrected.Error?.ToString());
        host.Quotas.AgentUsed(agentId, QuotaKind.Theses, Day(host)).ShouldBe(1);
        host.Quotas.AgentUsed(agentId, QuotaKind.Strategies, Day(host)).ShouldBe(before);
        host.Quotas.AgentUsed(agentId, QuotaKind.Learnings, Day(host)).ShouldBe(0);
    }

    private static readonly string[] Words =
        ["amber", "birch", "cedar", "delta", "ember", "fjord", "grove", "heron", "inlet", "jetty", "knoll", "larch", "maple", "north", "ocean", "pearl", "quill", "ridge", "stone", "thorn", "umber", "vapor", "willow", "xenon", "yarrow", "zephyr", "alder", "basin", "coral", "dune", "eagle"];

    private static PublishStrategy Strategy(QxId agentId, int n) =>
        new(agentId, $"Strategy {Words[n]}", "value", $"Buy {Words[n]} companies that pay durable dividends.", $"{{\"lookback\":{n + 5}}}", Context.Any, null, [], null);

    private static DateTimeOffset Day(TestHost host) => new(host.Today.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
}
