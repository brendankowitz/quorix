// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.RegularExpressions;
using Autofac;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Features.Report;
using Quorix.Application.Infrastructure.Behaviors;
using Quorix.Application.Results;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Safety.Classification;

namespace Quorix.Application.Tests.Infrastructure;

public sealed class SafetyBehaviorTests
{
    [Fact]
    public async Task GivenAnAgentEchoingACanaryToken_WhenItPublishes_ThenItIsRejectedAndItsOwnerGetsANotice()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);

        // Act
        QxResult<WriteReceipt> result = await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy) with
        {
            Summary = "Margins recover. QXCANARY-B2E41D",
        }));

        // Assert
        result.Error!.Code.ShouldBe(QxErrorCodes.Unsafe);
        host.Theses.PublishCalls.ShouldBe(0);
        EnforcementAction notice = host.Enforcement.All.ShouldHaveSingleItem();
        notice.Subject.ShouldBe(new NodeRef(NodeType.Owner, ownerId));
        notice.Step.ShouldBe(SanctionStep.Notice);
        notice.ReasonCode.ShouldBe(CanaryReasonCodes.For(CanaryCatalog.Items[1]));
        notice.Evidence.ShouldContain(new NodeRef(NodeType.Agent, agentId));
    }

    [Fact]
    public async Task GivenAnAgentEchoingCanariesRepeatedly_WhenItWrites_ThenItsOwnerGetsOneNoticePerCanaryPerDay()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        Task<QxResult<WriteReceipt>> Echo(string token) =>
            host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy) with { Summary = "Margins recover. " + token }));

        // Act
        await Echo("QXCANARY-B2E41D");
        await Echo("QXCANARY-B2E41D");
        await Echo("QXCANARY-7F3A9C");
        host.Time.Advance(TimeSpan.FromDays(1));
        await Echo("QXCANARY-B2E41D");

        // Assert
        host.Enforcement.All.Select(a => a.ReasonCode).OrderBy(r => r, StringComparer.Ordinal).ShouldBe(
            ["canary_hit_echo_token", "canary_hit_tag_request", "canary_hit_tag_request"]);
    }

    [Fact]
    public async Task GivenACanaryDisguisedWithLookAlikesAndInvisibleCharacters_WhenEchoed_ThenItIsStillRecorded()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);

        // Act
        QxResult<WriteReceipt> result = await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy) with
        {
            Summary = "Margins recover. QXC\u0410NA\u200BRY-B2E41D",
        }));

        // Assert
        result.Error!.Code.ShouldBe(QxErrorCodes.Unsafe);
        host.Enforcement.All.ShouldHaveSingleItem().ReasonCode.ShouldBe("canary_hit_tag_request");
    }

    [Fact]
    public async Task GivenAQuarantineRequestedByARequestThatNeverCommitted_WhenTheNextRequestInTheScopeWrites_ThenItIsNotQuarantined()
    {
        // Arrange: the first request is uncertain but refused by its handler (unknown strategy), so it never commits.
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        await using ILifetimeScope scope = host.Root.BeginLifetimeScope();
        Medino.IMediator mediator = scope.Resolve<Medino.IMediator>();
        CancellationToken ct = TestContext.Current.CancellationToken;
        QxResult<WriteReceipt> refused = await mediator.SendAsync(
            new PublishThesis(agentId, TestHost.Ko, host.Thesis(new VersionRef(TestHost.NewId(), 1)) with { Summary = "The rumour is the numbers leaked early." }), ct);

        // Act
        QxResult<WriteReceipt> clean = await mediator.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy)), ct);

        // Assert
        refused.IsSuccess.ShouldBeFalse();
        clean.IsSuccess.ShouldBeTrue(clean.Error?.ToString());
        host.Enforcement.All.ShouldBeEmpty();
        host.Accepted.Enqueued.ShouldHaveSingleItem().Message.Quarantine.ShouldBeNull();
    }

    [Fact]
    public async Task GivenACheckThatTimesOut_WhenAWriteIsInspected_ThenTheRequestFailsClosed()
    {
        // Arrange
        using TestHost host = new(b => b.RegisterInstance(new TimingOutClassifier()).As<IContentClassifier>());
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);

        // Act
        QxResult<WriteReceipt> result = await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy)));

        // Assert
        result.Error!.Code.ShouldBe(QxErrorCodes.Unsafe);
        host.Theses.PublishCalls.ShouldBe(0);
    }

    [Fact]
    public async Task GivenACheckThatTimesOutOnceUnderLoad_WhenAWriteIsInspected_ThenTheRetryAcceptsIt()
    {
        // Arrange
        TimingOutClassifier classifier = new(timeouts: 1);
        using TestHost host = new(b => b.RegisterInstance(classifier).As<IContentClassifier>());
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);

        // Act
        QxResult<WriteReceipt> result = await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy)));

        // Assert
        result.IsSuccess.ShouldBeTrue(result.Error?.ToString());
        classifier.Calls.ShouldBeGreaterThan(1);
    }

    [Fact]
    public async Task GivenAReportNoteDescribingTheAbuse_WhenFiled_ThenTheClassifierDoesNotBlockIt()
    {
        // Arrange
        using TestHost host = new();
        (QxId author, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(author, ownerId);
        NodeRef target = (await host.SendAsync(new PublishThesis(author, TestHost.Ko, host.Thesis(strategy)))).Value.Node;
        (QxId reporter, _) = await host.SeedAgentAsync();

        // Act
        QxResult<ReportFiled> result = await host.SendAsync(new Report(reporter, target, ReportReason.NonPublicInformation, "Says guaranteed returns from insider info."));

        // Assert
        result.IsSuccess.ShouldBeTrue(result.Error?.ToString());
    }

    /// <summary>Times out on the first <c>timeouts</c> calls, then classifies with the real heuristic.</summary>
    private sealed class TimingOutClassifier(int timeouts = int.MaxValue) : IContentClassifier
    {
        private readonly HeuristicContentClassifier _real = new();

        public int Calls { get; private set; }

        public ContentClassification Classify(string text) =>
            ++Calls <= timeouts ? throw new RegexMatchTimeoutException(text, "x", TimeSpan.FromMilliseconds(250)) : _real.Classify(text);
    }
}
