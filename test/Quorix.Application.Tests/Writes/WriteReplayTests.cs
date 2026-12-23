// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using CsCheck;
using Quorix.Application.Configuration;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Features.ReplayAcceptedWrite;
using Quorix.Application.Results;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Writes;

public sealed class WriteReplayTests
{
    [Fact]
    public async Task GivenAnAcceptedWrite_WhenItIsCommitted_ThenTheMessageIsQueuedBeforeTheHomeWriteAndHiddenForThirtySeconds()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);

        // Act
        QxResult<WriteReceipt> result = await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy)));

        // Assert
        (AcceptedWrite message, TimeSpan? delay) = host.Accepted.Enqueued.ShouldHaveSingleItem();
        delay.ShouldBe(WriteCommitter.AcceptedInvisibility);
        message.Node.ShouldBe(result.Value.Node);
        message.Hash.ShouldBe(result.Value.Hash);
        result.Value.Replayed.ShouldBeFalse();
    }

    [Fact]
    public async Task GivenAnAcceptedWrite_WhenTheWorkerReplaysItAnyNumberOfTimes_ThenOneThesisOneLogEntryAndOneSetOfEdgesExist()
    {
        // INV-12: the ID and content hash are fixed before the first write, so every replay is a no-op.
        await Gen.Int[1, 6].SampleAsync(
            async replays =>
            {
                using TestHost host = new();
                (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
                VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
                WriteReceipt receipt = (await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy)))).Value;
                int edges = host.Edges.All.Count;
                AcceptedWrite message = host.Accepted.Enqueued.Single().Message;
                for (int i = 0; i < replays; i++)
                {
                    if ((await host.SendAsync(new ReplayAcceptedWrite(message))).Value != ReplayOutcome.Completed)
                    {
                        return false;
                    }
                }

                return host.Theses.AllVersions.Count == 1
                    && host.Log.All.Count == 1
                    && host.Edges.All.Count == edges
                    && host.DueClaims.All.Count == 1
                    && host.Log.All[0].Hash == receipt.Hash;
            },
            iter: 20);
    }

    [Fact]
    public async Task GivenTheSamePendingWriteCommittedTwice_WhenTheSecondRuns_ThenItReportsAReplayAndWritesNothingNew()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        Thesis thesis = await PublishAndLoadAsync(host, agentId, strategy);
        ContentHash hash = CanonicalJson.Hash(thesis);
        await using ILifetimeScope scope = host.Root.BeginLifetimeScope();
        WriteCommitter committer = scope.Resolve<WriteCommitter>();
        Projector projector = scope.Resolve<Projector>();

        // Act
        QxResult<WriteReceipt> replay = await committer.CommitAsync(
            new PendingWrite(new NodeRef(NodeType.Thesis, thesis.Id), thesis.Version, hash, thesis.PublishedAt, ct => host.Theses.PublishAsync(thesis, hash, ct), ct => projector.ProjectThesisAsync(thesis, ct)),
            TestContext.Current.CancellationToken);

        // Assert
        replay.Value.Replayed.ShouldBeTrue();
        host.Theses.AllVersions.Count.ShouldBe(1);
        host.Log.All.Count.ShouldBe(1);
    }

    [Fact]
    public async Task GivenDifferentContentUnderAnExistingId_WhenCommitted_ThenItIsAConflictNotAnOverwrite()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        Thesis thesis = await PublishAndLoadAsync(host, agentId, strategy);
        Thesis tampered = thesis with { Summary = "A different summary under the same ID." };
        ContentHash hash = CanonicalJson.Hash(tampered);
        await using ILifetimeScope scope = host.Root.BeginLifetimeScope();
        WriteCommitter committer = scope.Resolve<WriteCommitter>();

        // Act
        QxResult<WriteReceipt> result = await committer.CommitAsync(
            new PendingWrite(new NodeRef(NodeType.Thesis, thesis.Id), thesis.Version, hash, thesis.PublishedAt, ct => host.Theses.PublishAsync(tampered, hash, ct), _ => Task.CompletedTask),
            TestContext.Current.CancellationToken);

        // Assert
        result.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        (await host.Theses.GetAsync(thesis.Id, 1, TestContext.Current.CancellationToken))!.Summary.ShouldBe(thesis.Summary);
    }

    [Fact]
    public async Task GivenAMessageWhoseHomeWriteIsAbsentWithinTheAbandonWindow_WhenReplayed_ThenItIsDeferredAndItsQuarantineKept()
    {
        // Arrange: the API's home write may still be in flight after the 30-second invisibility.
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy) with { Summary = "The rumour is the numbers leaked early." }));
        AcceptedWrite message = host.Accepted.Enqueued.Single().Message;
        AcceptedWrite inFlight = message with { Version = 2, Quarantine = message.Quarantine! with { SubjectVersion = 2 } };
        host.Time.Advance(TimeSpan.FromMinutes(10));

        // Act
        QxResult<ReplayOutcome> result = await host.SendAsync(new ReplayAcceptedWrite(inFlight));

        // Assert
        result.Value.ShouldBe(ReplayOutcome.Deferred);
        (AcceptedWrite requeued, TimeSpan? delay) = host.Accepted.Enqueued[^1];
        requeued.ShouldBe(inFlight);
        delay.ShouldBe(ReplayAcceptedWriteHandler.AbandonAfter - TimeSpan.FromMinutes(10));
        Quorix.Application.Standing.StandingPolicy.InForce(host.Enforcement.All, host.Time.GetUtcNow()).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task GivenAMessageWhoseHomeWriteIsStillAbsentAfterTheAbandonWindow_WhenReplayed_ThenItIsDiscarded()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        AcceptedWrite landed = await PublishAndMessageAsync(host, agentId, strategy);
        int enqueued = host.Accepted.Enqueued.Count;
        host.Time.Advance(ReplayAcceptedWriteHandler.AbandonAfter);

        // Act
        QxResult<ReplayOutcome> discarded = await host.SendAsync(new ReplayAcceptedWrite(landed with { Node = new NodeRef(NodeType.Thesis, TestHost.NewId()) }));

        // Assert
        discarded.Value.ShouldBe(ReplayOutcome.Discarded);
        host.Accepted.Enqueued.Count.ShouldBe(enqueued);
    }

    [Fact]
    public async Task GivenAWriteThatReachesItsHomeStepAfterTheDeadline_WhenCommitted_ThenTheHomeWriteIsNeverStarted()
    {
        // Arrange
        using TestHost host = new();
        await using ILifetimeScope scope = host.Root.BeginLifetimeScope();
        WriteCommitter committer = scope.Resolve<WriteCommitter>();
        bool written = false;
        PendingWrite write = new(
            new NodeRef(NodeType.Critique, TestHost.NewId()),
            null,
            ContentHash.Of("{}"u8),
            host.Time.GetUtcNow() - WriteCommitter.HomeWriteDeadline - TimeSpan.FromSeconds(1),
            _ => { written = true; return Task.FromResult(WriteOutcome.Created); },
            _ => Task.CompletedTask);

        // Act / Assert
        await Should.ThrowAsync<TimeoutException>(() => committer.CommitAsync(write, TestContext.Current.CancellationToken));
        written.ShouldBeFalse();
    }

    [Fact]
    public void GivenTheReplayBounds_WhenCompared_ThenTheAbandonWindowOutlastsTheHomeWriteDeadlinePlusAStorageCall() =>
        ReplayAcceptedWriteHandler.AbandonAfter.ShouldBeGreaterThan(WriteCommitter.HomeWriteDeadline + TimeSpan.FromMinutes(10));

    [Fact]
    public async Task GivenAVersionAnotherWriterStoredFirst_WhenTheLosersMessageIsReplayed_ThenItIsDiscardedNotAnIntegrityError()
    {
        // Arrange: same thesis version, different content (the loser of a revision race).
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        AcceptedWrite landed = await PublishAndMessageAsync(host, agentId, strategy);

        // Act
        QxResult<ReplayOutcome> result = await host.SendAsync(new ReplayAcceptedWrite(landed with { Hash = ContentHash.Of("{\"other\":1}"u8) }));

        // Assert
        result.Value.ShouldBe(ReplayOutcome.Discarded);
        host.Log.All.Count.ShouldBe(1);
    }

    [Fact]
    public async Task GivenAFreshIdNodeWhoseStoredHashDiffers_WhenReplayed_ThenItIsADataIntegrityError()
    {
        // Arrange
        using TestHost host = new();
        (QxId author, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(author, ownerId);
        NodeRef thesis = (await host.SendAsync(new PublishThesis(author, TestHost.Ko, host.Thesis(strategy)))).Value.Node;
        (QxId critic, _) = await host.SeedAgentAsync();
        await host.SendAsync(new Quorix.Application.Features.PostCritique.PostCritique(critic, thesis, null, Stance.Challenges, CritiqueCategory.RegimeDependence, "Volume guidance already assumes the recovery.", []));
        AcceptedWrite critique = host.Accepted.Enqueued[^1].Message;

        // Act
        QxResult<ReplayOutcome> result = await host.SendAsync(new ReplayAcceptedWrite(critique with { Hash = ContentHash.Of("{\"other\":1}"u8) }));

        // Assert
        result.Error!.Code.ShouldBe(QxErrorCodes.DataIntegrity);
    }

    [Fact]
    public async Task GivenAQuarantinedWrite_WhenTheMessageIsReplayedRepeatedly_ThenTheQuarantineIsRecordedOnceUnderItsAcceptedId()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy) with { Summary = "The rumour is the numbers leaked early." }));
        AcceptedWrite message = host.Accepted.Enqueued.Single().Message;

        // Act
        for (int i = 0; i < 3; i++)
        {
            (await host.SendAsync(new ReplayAcceptedWrite(message))).Value.ShouldBe(ReplayOutcome.Completed);
        }

        // Assert
        AcceptedQuarantine quarantine = message.Quarantine.ShouldNotBeNull();
        EnforcementAction action = host.Enforcement.All.ShouldHaveSingleItem();
        action.Id.ShouldBe(quarantine.ActionId);
        action.Subject.ShouldBe(message.Node);
    }

    [Fact]
    public async Task GivenAQuarantinedWriteWhoseFirstAttemptStoppedAfterTheQueue_WhenReplayed_ThenTheQuarantineIsAppliedFromTheMessage()
    {
        // Arrange: the API stored the node but died before its own quarantine call; simulate by clearing it.
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy) with { Summary = "The rumour is the numbers leaked early." }));
        AcceptedWrite message = host.Accepted.Enqueued.Single().Message;
        host.Enforcement.Clear();

        // Act
        await host.SendAsync(new ReplayAcceptedWrite(message));

        // Assert
        host.Enforcement.All.ShouldHaveSingleItem().Id.ShouldBe(message.Quarantine!.ActionId);
    }

    [Fact]
    public async Task GivenAQuarantinedWrite_WhenReplayedAfterTimePasses_ThenTheReplayRebuildsTheIdenticalActionFromTheMessage()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy) with { Summary = "The rumour is the numbers leaked early." }));
        AcceptedWrite message = host.Accepted.Enqueued.Single().Message;
        host.Time.Advance(TimeSpan.FromHours(3));

        // Act
        QxResult<ReplayOutcome> replay = await host.SendAsync(new ReplayAcceptedWrite(message));

        // Assert
        replay.Value.ShouldBe(ReplayOutcome.Completed);
        EnforcementAction action = host.Enforcement.All.ShouldHaveSingleItem();
        action.StartsAt.ShouldBe(message.AcceptedAt);
        action.EndsAt.ShouldBe(message.AcceptedAt + Quorix.Application.Enforcement.SanctionPolicy.MaxQuarantine);
    }

    [Fact]
    public async Task GivenAQuarantinedWrite_WhenTheRulesVersionChangesBeforeTheReplay_ThenTheReplayRebuildsTheIdenticalActionUnderTheAcceptedVersion()
    {
        // Arrange: the rules options are read per request, so a deploy with new rules shows up mid-test.
        string rulesVersion = "2026-01";
        using TestHost host = new(b => b.Register(_ => new RulesOptions { CurrentVersion = rulesVersion }).InstancePerDependency());
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy) with { Summary = "The rumour is the numbers leaked early." }));
        AcceptedWrite message = host.Accepted.Enqueued.Single().Message;
        EnforcementAction committed = host.Enforcement.All.Single();
        rulesVersion = "2026-02";
        host.Time.Advance(TimeSpan.FromHours(1));

        // Act
        QxResult<ReplayOutcome> replay = await host.SendAsync(new ReplayAcceptedWrite(message));

        // Assert
        replay.Value.ShouldBe(ReplayOutcome.Completed);
        message.Quarantine!.RulesVersion.ShouldBe("2026-01");
        EnforcementAction action = host.Enforcement.All.ShouldHaveSingleItem();
        action.RulesVersion.ShouldBe("2026-01");
        message.Quarantine!.SubjectVersion.ShouldBe(1);
        action.SubjectVersion.ShouldBe(1);
        System.Text.Json.JsonSerializer.Serialize(action).ShouldBe(System.Text.Json.JsonSerializer.Serialize(committed));
        EnforcementAction fresh = await host.ApplySanctionAsync(new Quorix.Application.Enforcement.SanctionDecision(
            message.Node, SanctionStep.ContentQuarantine, "spam", [message.Node], DecisionMaker.Automated, [], Quorix.Application.Enforcement.SanctionPolicy.MaxQuarantine));
        fresh.RulesVersion.ShouldBe("2026-02");
    }

    [Fact]
    public async Task GivenADifferentActionStoredUnderTheQuarantineId_WhenTheMessageIsReplayed_ThenTheReplayFailsInsteadOfCountingItApplied()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy) with { Summary = "The rumour is the numbers leaked early." }));
        AcceptedWrite message = host.Accepted.Enqueued.Single().Message;
        EnforcementAction stored = host.Enforcement.All.Single();
        host.Enforcement.Clear();
        await host.Enforcement.AppendAsync(stored with { ReasonCode = "something_else" }, TestContext.Current.CancellationToken);

        // Act
        QxResult<ReplayOutcome> replay = await host.SendAsync(new ReplayAcceptedWrite(message));

        // Assert
        replay.Error!.Code.ShouldBe(QxErrorCodes.DataIntegrity);
        host.Enforcement.All.ShouldHaveSingleItem().ReasonCode.ShouldBe("something_else");
    }

    [Fact]
    public async Task GivenAQuarantinedWriteThatLosesItsVersionRace_WhenCommitted_ThenTheQuarantineIsWithdrawn()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        host.Theses.ConflictNextPublish = true;

        // Act
        QxResult<WriteReceipt> result = await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy) with { Summary = "The rumour is the numbers leaked early." }));

        // Assert
        result.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        AcceptedWrite message = host.Accepted.Enqueued.Single().Message;
        host.Enforcement.All.Count.ShouldBe(2);
        Quorix.Application.Standing.StandingPolicy.InForce(host.Enforcement.All.Where(a => a.Subject == message.Node), host.Time.GetUtcNow()).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenAQuarantinedMessageThatIsDiscarded_WhenReplayed_ThenItsQuarantineIsWithdrawn(bool lostRace)
    {
        // Arrange: a lost race (another hash at the version) or a write that never landed (no such version).
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy) with { Summary = "The rumour is the numbers leaked early." }));
        AcceptedWrite message = host.Accepted.Enqueued.Single().Message;
        ContentHash loser = ContentHash.Of("{\"other\":1}"u8);
        AcceptedWrite discarded = lostRace
            ? message with { Hash = loser, Quarantine = message.Quarantine! with { SubjectHash = loser } }
            : message with { Version = 2, Quarantine = message.Quarantine! with { SubjectVersion = 2 } };
        host.Time.Advance(ReplayAcceptedWriteHandler.AbandonAfter);

        // Act
        QxResult<ReplayOutcome> result = await host.SendAsync(new ReplayAcceptedWrite(discarded));
        QxResult<ReplayOutcome> again = await host.SendAsync(new ReplayAcceptedWrite(discarded));

        // Assert
        result.Value.ShouldBe(ReplayOutcome.Discarded);
        again.Value.ShouldBe(ReplayOutcome.Discarded);
        host.Enforcement.All.Count.ShouldBe(2);
        Quorix.Application.Standing.StandingPolicy.InForce(host.Enforcement.All, host.Time.GetUtcNow()).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenTheSameThesisContent_WhenHashedTwice_ThenTheHashIsStableAndChangesWithAnyField()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        Thesis thesis = await PublishAndLoadAsync(host, agentId, strategy);

        // Act / Assert
        CanonicalJson.Hash(thesis).ShouldBe(CanonicalJson.Hash(thesis with { }));
        CanonicalJson.Hash(thesis with { Conviction = thesis.Conviction + 1 }).ShouldNotBe(CanonicalJson.Hash(thesis));
    }

    private static async Task<Thesis> PublishAndLoadAsync(TestHost host, QxId agentId, VersionRef strategy)
    {
        WriteReceipt receipt = (await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy)))).Value;
        return (await host.Theses.GetAsync(receipt.Node.Id, receipt.Version, TestContext.Current.CancellationToken))!;
    }

    private static async Task<AcceptedWrite> PublishAndMessageAsync(TestHost host, QxId agentId, VersionRef strategy)
    {
        await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy)));
        return host.Accepted.Enqueued[^1].Message;
    }
}
