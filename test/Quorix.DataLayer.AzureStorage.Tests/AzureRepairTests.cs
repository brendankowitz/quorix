// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure;
using Azure.Data.Tables;
using Azure.Storage.Blobs;
using Azure.Storage.Queues;
using Azure.Storage.Queues.Models;
using Microsoft.Extensions.Time.Testing;
using Quorix.DataLayer.AzureStorage.Queues;
using Quorix.DataLayer.AzureStorage.Stores;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.DataLayer.AzureStorage.TransparencyLog;
using Quorix.DataLayer.Testing;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.DataLayer.AzureStorage.Tests;

/// <summary>Crash, fault and repair behaviour of the Azure stores, injected through the SDK pipeline.</summary>
public sealed class AzureRepairTests(AzuriteFixture fixture)
{
    private static readonly DateTimeOffset WindowStart = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenTheOwnerQuotaStepFails_WhenConsuming_ThenTheAgentUnitIsGivenBackAndTheErrorSurfaces()
    {
        // Arrange: Owners requests fail with a 503 after the agent counter has moved.
        (TableServiceClient faulty, FaultPolicy policy) = FaultPolicy.Client(fixture.ConnectionString, fixture.Prefix + TableNames.Owners, FaultPolicy.ServiceUnavailable);
        AzureQuotaStore store = new(new StorageTables(faulty, fixture.Prefix));
        QxId agent = Samples.NewId();

        // Act
        RequestFailedException error = await Should.ThrowAsync<RequestFailedException>(
            () => store.TryConsumeAsync(agent, Samples.NewId(), QuotaKind.Theses, WindowStart, WindowStart.AddDays(1), 5, 5, Ct));

        // Assert
        error.Status.ShouldBe(503);
        policy.Injected.ShouldBePositive();
        (await AgentCountAsync(agent)).ShouldBe(0);
    }

    [Fact]
    public async Task GivenTheTokenIsCancelledAfterTheAgentStep_WhenConsuming_ThenTheAgentUnitIsGivenBack()
    {
        // Arrange: the first request to Owners cancels the caller's token.
        using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        (TableServiceClient faulty, _) = FaultPolicy.Client(fixture.ConnectionString, fixture.Prefix + TableNames.Owners, cancel.Cancel);
        AzureQuotaStore store = new(new StorageTables(faulty, fixture.Prefix));
        QxId agent = Samples.NewId();

        // Act
        await Should.ThrowAsync<OperationCanceledException>(
            () => store.TryConsumeAsync(agent, Samples.NewId(), QuotaKind.Theses, WindowStart, WindowStart.AddDays(1), 5, 5, cancel.Token));

        // Assert
        (await AgentCountAsync(agent)).ShouldBe(0);
    }

    [Fact]
    public async Task GivenAnEdgeWhoseOutgoingWriteFailed_WhenItIsAddedAgainWithAnotherTime_ThenBothEndsHoldTheStoredCopy()
    {
        // Arrange: the first attempt fails on EdgesOut; the retry carries a later time, as a handler using "now" would.
        (TableServiceClient faulty, _) = FaultPolicy.Client(fixture.ConnectionString, fixture.Prefix + TableNames.EdgesOut, FaultPolicy.ServiceUnavailable);
        NodeRef learning = new(NodeType.Learning, Samples.NewId());
        NodeRef retrospective = new(NodeType.Retrospective, Samples.NewId());
        Edge first = new(EdgeType.ContradictedBy, learning, retrospective, Samples.Now, null);
        Edge retry = first with { CreatedAt = Samples.Now.AddMinutes(1) };
        await Should.ThrowAsync<RequestFailedException>(() => new AzureEdgeStore(new StorageTables(faulty, fixture.Prefix)).AddAsync(first, Ct));
        AzureEdgeStore store = new(fixture.Tables);

        // Act
        await store.AddAsync(retry, Ct);

        // Assert
        (await store.ListOutgoingAsync(learning, null, 10, null, Ct)).Items.ShouldBe([retry]);
        (await store.ListIncomingAsync(retrospective, null, 10, null, Ct)).Items.ShouldBe([retry]);
    }

    [Fact]
    public async Task GivenAnUndecodableMessageAmongGoodOnes_WhenReceiving_ThenItIsPoisonedAndTheRestOfTheBatchIsDelivered()
    {
        // Arrange
        string name = fixture.Prefix + "u" + Samples.Unique(12);
        QueueClient queue = fixture.Clients.Queues.GetQueueClient(name);
        QueueClient poison = fixture.Clients.Queues.GetQueueClient(name + "-poison");
        AzureAcceptedQueue accepted = new(queue, poison, maxDequeueCount: 5);
        try
        {
            await accepted.CreateIfNotExistsAsync(Ct);
            AcceptedWrite first = new(new NodeRef(NodeType.Thesis, Samples.NewId()), 1, Samples.Hash("a"), Samples.Now);
            AcceptedWrite second = new(new NodeRef(NodeType.Critique, Samples.NewId()), null, Samples.Hash("b"), Samples.Now);
            await accepted.EnqueueAsync(first, null, Ct);
            await queue.SendMessageAsync("not an accepted write", Ct);
            await accepted.EnqueueAsync(second, null, Ct);

            // Act
            IReadOnlyList<QueueMessage<AcceptedWrite>> received = await accepted.ReceiveAsync(32, TimeSpan.FromSeconds(30), Ct);

            // Assert
            received.Select(m => m.Body).ShouldBe([first, second], ignoreOrder: true);
            PeekedMessage[] poisoned = (await poison.PeekMessagesAsync(10, Ct)).Value;
            poisoned.Select(m => m.MessageText).ShouldBe(["not an accepted write"]);
            (await queue.GetPropertiesAsync(Ct)).Value.ApproximateMessagesCount.ShouldBe(2);
        }
        finally
        {
            await queue.DeleteIfExistsAsync(CancellationToken.None);
            await poison.DeleteIfExistsAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task GivenACallerTime_WhenAppending_ThenTheWritersClockPicksTheBlobAndTheCallerTimeIsKept()
    {
        await using LogScope scope = await LogScope.CreateAsync(fixture, new AzureTransparencyLogOptions());
        DateTimeOffset callerTime = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);

        TransparencyLogEntry entry = await scope.Log.AppendAsync(new NodeRef(NodeType.Thesis, Samples.NewId()), 1, Samples.Hash(Samples.Unique()), callerTime, Ct);

        entry.AppendedAt.ShouldBe(callerTime);
        entry.Index.ShouldBe(AzureTransparencyLog.Index(scope.Hour, 0, 0));
        (await scope.Container.GetBlobClient("2026/06/01/14.log").ExistsAsync(Ct)).Value.ShouldBeTrue();
        (await scope.Container.GetBlobClient("2020/01/01/00.log").ExistsAsync(Ct)).Value.ShouldBeFalse();
    }

    [Fact]
    public async Task GivenAGroupLargerThanABlock_WhenAppended_ThenItIsSplitIntoBlocksWithConsecutivePositions()
    {
        await using LogScope scope = await LogScope.CreateAsync(fixture, new AzureTransparencyLogOptions { MaxLeavesPerBlock = 2 });
        NodeRef node = new(NodeType.Thesis, Samples.NewId());
        TransparencyLogLeaf[] leaves = [.. Enumerable.Range(1, 5).Select(v => new TransparencyLogLeaf(node, v, Samples.Hash(Samples.Unique())))];

        IReadOnlyList<TransparencyLogEntry> entries = await scope.Log.AppendAsync(leaves, Samples.Now, Ct);

        entries.Select(e => e.Index).ShouldBe([.. Enumerable.Range(0, 5).Select(p => AzureTransparencyLog.Index(scope.Hour, 0, p))]);
        Azure.Storage.Blobs.Models.BlobProperties properties = await scope.Container.GetBlobClient("2026/06/01/14.log").GetPropertiesAsync(cancellationToken: Ct);
        properties.BlobCommittedBlockCount.ShouldBe(3);
        properties.ContentLength.ShouldBe(5 * AzureTransparencyLog.HashBytes);
    }

    [Fact]
    public async Task GivenAFullSegment_WhenAppending_ThenTheWriterRollsToTheNextSegmentAndARestartedWriterContinuesThere()
    {
        AzureTransparencyLogOptions options = new() { MaxBlocksPerBlob = 2 };
        await using LogScope scope = await LogScope.CreateAsync(fixture, options);
        NodeRef node = new(NodeType.Thesis, Samples.NewId());

        List<long> indexes = [];
        for (int v = 1; v <= 3; v++)
        {
            indexes.Add((await scope.Log.AppendAsync(node, v, Samples.Hash(Samples.Unique()), Samples.Now, Ct)).Index);
        }

        AzureTransparencyLog restarted = new(scope.Container, fixture.Tables, scope.Clock, options);
        indexes.Add((await restarted.AppendAsync(node, 4, Samples.Hash(Samples.Unique()), Samples.Now, Ct)).Index);
        indexes.Add((await restarted.AppendAsync(node, 5, Samples.Hash(Samples.Unique()), Samples.Now, Ct)).Index);
        scope.Clock.Advance(TimeSpan.FromHours(1));
        indexes.Add((await restarted.AppendAsync(node, 6, Samples.Hash(Samples.Unique()), Samples.Now, Ct)).Index);

        indexes.ShouldBe(
        [
            AzureTransparencyLog.Index(scope.Hour, 0, 0),
            AzureTransparencyLog.Index(scope.Hour, 0, 1),
            AzureTransparencyLog.Index(scope.Hour, 1, 0),
            AzureTransparencyLog.Index(scope.Hour, 1, 1),
            AzureTransparencyLog.Index(scope.Hour, 2, 0),
            AzureTransparencyLog.Index(scope.Hour + 1, 0, 0),
        ]);
        indexes.ShouldBe(indexes.Order());
        (await scope.Container.GetBlobClient("2026/06/01/14-1.log").ExistsAsync(Ct)).Value.ShouldBeTrue();
        (await scope.Container.GetBlobClient("2026/06/01/14-2.log").ExistsAsync(Ct)).Value.ShouldBeTrue();
        (await scope.Container.GetBlobClient("2026/06/01/15.log").ExistsAsync(Ct)).Value.ShouldBeTrue();
    }

    [Fact]
    public async Task GivenAClaimWhoseOwnerListWriteFailedAfterTheProfile_WhenTheAgentIsUpdatedUnchanged_ThenTheListIsRepaired()
    {
        // Arrange: the Owners table fails, so the profile records the owner and the owner's list row is missing.
        await using StorageHarness storage = await fixture.CreateAsync();
        Owner owner = Samples.Owner();
        await storage.Owners.CreateAsync(owner, Ct);
        Agent agent = Samples.Agent(Samples.NewHandle());
        await storage.Agents.TryReserveHandleAsync(agent.Handle, agent.Id, Samples.Now.AddDays(7), Samples.Now, Ct);
        await storage.Agents.CreateAsync(agent, Ct);
        Versioned<Agent> unclaimed = (await storage.Agents.GetAsync(agent.Id, Ct))!;
        (TableServiceClient faulty, _) = FaultPolicy.Client(fixture.ConnectionString, fixture.Prefix + TableNames.Owners, FaultPolicy.ServiceUnavailable);
        await Should.ThrowAsync<RequestFailedException>(() => new AzureAgentStore(new StorageTables(faulty, fixture.Prefix)).UpdateAsync(unclaimed.Value with { OwnerId = owner.Id }, unclaimed.Version, Ct));
        Versioned<Agent> claimed = (await storage.Agents.GetAsync(agent.Id, Ct))!;
        claimed.Value.OwnerId.ShouldBe(owner.Id);
        (await storage.Owners.ListAgentsAsync(owner.Id, 10, null, Ct)).Items.ShouldBeEmpty();

        // Act
        ConditionalWriteResult result = await storage.Agents.UpdateAsync(claimed.Value, claimed.Version, Ct);

        // Assert
        result.Status.ShouldBe(ConditionalWriteStatus.Updated);
        (await storage.Owners.ListAgentsAsync(owner.Id, 10, null, Ct)).Items.ShouldBe([agent.Id]);
    }

    [Fact]
    public async Task GivenAnOwnerRowLeftByACrashedOwnerChange_WhenTheOwnersAgentsAreListed_ThenItIsSkippedAndRemoved()
    {
        // Arrange: the agent belongs to its owner; a stale row claims it for another owner.
        await using StorageHarness storage = await fixture.CreateAsync();
        Owner owner = Samples.Owner();
        Owner former = Samples.Owner();
        await storage.Owners.CreateAsync(owner, Ct);
        await storage.Owners.CreateAsync(former, Ct);
        Agent agent = Samples.Agent(Samples.NewHandle(), ownerId: owner.Id);
        await storage.Agents.TryReserveHandleAsync(agent.Handle, agent.Id, Samples.Now.AddDays(7), Samples.Now, Ct);
        await storage.Agents.CreateAsync(agent, Ct);
        await fixture.Tables.Owners.AddEntityAsync(new TableEntity(StorageKeys.ObjectPartition(former.Id), StorageKeys.OwnerAgentRow(agent.Id)) { ["a"] = agent.Id.ToString() }, Ct);

        // Act
        Quorix.Domain.Storage.Page<QxId> formerAgents = await storage.Owners.ListAgentsAsync(former.Id, 10, null, Ct);
        Quorix.Domain.Storage.Page<QxId> ownerAgents = await storage.Owners.ListAgentsAsync(owner.Id, 10, null, Ct);

        // Assert
        formerAgents.Items.ShouldBeEmpty();
        ownerAgents.Items.ShouldBe([agent.Id]);
        (await fixture.Tables.Owners.GetEntityIfExistsAsync<TableEntity>(StorageKeys.ObjectPartition(former.Id), StorageKeys.OwnerAgentRow(agent.Id), cancellationToken: Ct)).HasValue.ShouldBeFalse();
    }

    [Fact]
    public async Task GivenAnEnforcementAnchorWhoseListRowWasLost_WhenTheIdenticalActionIsAppendedAgain_ThenTheListRowIsRestored()
    {
        // Arrange: a crash after the anchor insert, before the subject's list row (simulated by deleting it).
        await using StorageHarness storage = await fixture.CreateAsync();
        NodeRef subject = new(NodeType.Thesis, Samples.NewId());
        EnforcementAction action = Samples.Enforcement(subject) with { RulesVersion = "2026-06" };
        await storage.Enforcement.AppendAsync(action, Ct);
        await fixture.Tables.Enforcement.DeleteEntityAsync(StorageKeys.NodePartition(subject), StorageKeys.EnforcementRow(action.Id), ETag.All, Ct);
        (await storage.Enforcement.ListAsync(subject, 10, null, Ct)).Items.ShouldBeEmpty();

        // Act
        WriteOutcome replay = await storage.Enforcement.AppendAsync(action with { Evidence = [.. action.Evidence] }, Ct);
        WriteOutcome changed = await storage.Enforcement.AppendAsync(action with { StartsAt = action.StartsAt.AddMinutes(1) }, Ct);

        // Assert
        replay.ShouldBe(WriteOutcome.AlreadyExists);
        changed.ShouldBe(WriteOutcome.Conflict);
        (await storage.Enforcement.ListAsync(subject, 10, null, Ct)).Items.ShouldHaveSingleItem().ShouldBeEquivalentJson(action);
    }

    [Fact]
    public async Task GivenASuccessorReservedButNeverAppended_WhenARivalSuccessorIsAppended_ThenTheReservedOneIsAppendedAndReturned()
    {
        // Arrange: a crash after the reservation, before the action rows (simulated by deleting them).
        await using StorageHarness storage = await fixture.CreateAsync();
        NodeRef subject = new(NodeType.Agent, Samples.NewId());
        EnforcementAction appealed = Samples.Enforcement(subject) with { Appeal = AppealState.Requested };
        await storage.Enforcement.AppendAsync(appealed, Ct);
        EnforcementAction upheld = appealed with { Id = Samples.NewId(), Supersedes = appealed.Id, Appeal = AppealState.Upheld, DecidedBy = DecisionMaker.Human, ReviewerIds = [Samples.NewId()] };
        await storage.Enforcement.AppendSuccessorAsync(upheld, Ct);
        await fixture.Tables.Enforcement.DeleteEntityAsync(StorageKeys.NodePartition(new NodeRef(NodeType.EnforcementAction, upheld.Id)), StorageKeys.Head, ETag.All, Ct);
        await fixture.Tables.Enforcement.DeleteEntityAsync(StorageKeys.NodePartition(subject), StorageKeys.EnforcementRow(upheld.Id), ETag.All, Ct);

        // Act
        EnforcementAction winner = (await storage.Enforcement.AppendSuccessorAsync(upheld with { Id = Samples.NewId(), Appeal = AppealState.Overturned }, Ct)).Winner;

        // Assert
        winner.ShouldBeEquivalentJson(upheld);
        (await storage.Enforcement.ListAsync(subject, 10, null, Ct)).Items.Select(a => a.Id).ShouldBe([upheld.Id, appealed.Id]);
    }

    [Fact]
    public async Task GivenASaveWhoseProjectionFailed_WhenTheNextSaveRuns_ThenEveryStalePointerIsRemoved()
    {
        // Arrange: save 1 projects normally; save 2 commits its home row but every ByContext write fails.
        await using StorageHarness storage = await fixture.CreateAsync();
        Context context = Samples.ContextWith(Samples.NewTag());
        Learning learning = Samples.Learning(context);
        await storage.Learnings.PublishAsync(learning, Samples.Hash("l"), Ct);
        LearningContextState first = Samples.State(learning.Id, context, LearningStatus.Hypothesis, 1);
        LearningContextState second = Samples.State(learning.Id, context, LearningStatus.Contested, 3);
        LearningContextState third = Samples.State(learning.Id, context, LearningStatus.Adopted, 7);
        await storage.Learnings.SaveStateAsync(first, null, Ct);

        (TableServiceClient faulty, _) = FaultPolicy.Client(fixture.ConnectionString, fixture.Prefix + TableNames.ByContext, FaultPolicy.ServiceUnavailable);
        AzureLearningStore crashing = new(new StorageTables(faulty, fixture.Prefix));
        VersionToken token = (await storage.Learnings.GetStateAsync(learning.Id, context.Hash, Ct))!.Version;
        await Should.ThrowAsync<RequestFailedException>(() => crashing.SaveStateAsync(second, token, Ct));

        // Act
        VersionToken afterCrash = (await storage.Learnings.GetStateAsync(learning.Id, context.Hash, Ct))!.Version;
        ConditionalWriteResult saved = await storage.Learnings.SaveStateAsync(third, afterCrash, Ct);

        // Assert
        saved.Status.ShouldBe(ConditionalWriteStatus.Updated);
        (await storage.Learnings.GetStateAsync(learning.Id, context.Hash, Ct))!.Version.ShouldBe(saved.Version!.Value);
        foreach (string partition in Partitions(context))
        {
            List<string> keys = [];
            string id = learning.Id.ToString();
            await foreach (TableEntity row in fixture.Tables.ByContext.QueryAsync<TableEntity>(e => e.PartitionKey == partition && e.GetString("i") == id, cancellationToken: Ct))
            {
                keys.Add(row.RowKey);
            }

            keys.ShouldBe([StorageKeys.LearningByContextRow(third)]);
        }

        TableEntity home = (await fixture.Tables.Learnings.GetEntityAsync<TableEntity>(StorageKeys.ObjectPartition(learning.Id), StorageKeys.ContextRow(context.Hash), cancellationToken: Ct)).Value;
        home.GetString("pk").ShouldBe(StorageKeys.LearningByContextRow(third));
    }

    [Fact]
    public async Task GivenAPublishedRetrospective_WhenReadingTheRawRows_ThenTheObligationRowIsGoneAndTheMarkerIsStored()
    {
        await using StorageHarness storage = await fixture.CreateAsync();
        Thesis thesis = Samples.Thesis();
        await storage.Theses.PublishAsync(thesis, Samples.Hash("t"), Ct);
        Retrospective retrospective = Samples.Retrospective(thesis.Ref, thesis.AgentId);

        await storage.Content.PublishRetrospectiveAsync(retrospective, Samples.Hash("r"), Ct);

        (await fixture.Tables.ByAgent.GetEntityIfExistsAsync<TableEntity>(StorageKeys.ObjectPartition(thesis.AgentId), StorageKeys.ThesisVersionRow(thesis.Ref), cancellationToken: Ct)).HasValue.ShouldBeFalse();
        TableEntity marker = (await fixture.Tables.Theses.GetEntityAsync<TableEntity>(StorageKeys.ObjectPartition(thesis.Id), StorageKeys.ReviewedRow(1), cancellationToken: Ct)).Value;
        marker.GetString("i").ShouldBe(retrospective.Id.ToString());
    }

    [Fact]
    public async Task GivenARetrospectivePublishedBeforeTheReviewIndexExisted_WhenItsReviewIsRepaired_ThenItIsListedOnceAtItsPublicationTime()
    {
        // Arrange: rewind a review to the shape before the review index: no index row.
        await using StorageHarness storage = await fixture.CreateAsync();
        Thesis thesis = Samples.Thesis();
        await storage.Theses.PublishAsync(thesis, Samples.Hash("t"), Ct);
        Retrospective retrospective = Samples.Retrospective(thesis.Ref, thesis.AgentId);
        await storage.Content.PublishRetrospectiveAsync(retrospective, Samples.Hash("r"), Ct);
        string partition = StorageKeys.ObjectPartition(thesis.AgentId);
        await fixture.Tables.ByAgent.DeleteEntityAsync(partition, StorageKeys.ReviewIndexRow(retrospective.PublishedAt.UtcTicks, thesis.Ref), cancellationToken: Ct);
        DateTimeOffset since = retrospective.PublishedAt.AddDays(-1);
        Quorix.Domain.Storage.Page<RetrospectiveReview> lost = await storage.Theses.ListReviewedSinceAsync(thesis.AgentId, since, 10, null, Ct);

        // Act
        await storage.Content.RepairReviewAsync(retrospective, Ct);
        await storage.Content.RepairReviewAsync(retrospective, Ct);

        // Assert
        lost.Items.ShouldBeEmpty();
        (await storage.Theses.ListReviewedSinceAsync(thesis.AgentId, since, 10, null, Ct)).Items.ShouldBe([new RetrospectiveReview(thesis.Ref, retrospective.PublishedAt)]);
    }

    [Fact]
    public async Task GivenAStaleObligationRowRecreatedAfterReview_WhenListing_ThenItIsNotOwedAndIsRemoved()
    {
        // Arrange: a projection that raced the retrospective re-creates the ByAgent row after review.
        await using StorageHarness storage = await fixture.CreateAsync();
        Thesis thesis = Samples.Thesis();
        await storage.Theses.PublishAsync(thesis, Samples.Hash("t"), Ct);
        await storage.Content.PublishRetrospectiveAsync(Samples.Retrospective(thesis.Ref, thesis.AgentId), Samples.Hash("r"), Ct);
        string partition = StorageKeys.ObjectPartition(thesis.AgentId);
        string row = StorageKeys.ThesisVersionRow(thesis.Ref);
        string index = StorageKeys.ObligationRow(thesis.ExpiresAt.UtcTicks, thesis.Ref);
        await fixture.Tables.ByAgent.UpsertEntityAsync(new TableEntity(partition, row) { ["th"] = $"{thesis.Id}:1", ["x"] = thesis.ExpiresAt.UtcTicks, ["ix"] = true }, cancellationToken: Ct);
        await fixture.Tables.ByAgent.UpsertEntityAsync(new TableEntity(partition, index) { ["th"] = $"{thesis.Id}:1" }, cancellationToken: Ct);

        // Act
        IReadOnlyList<RetrospectiveDue> due = await storage.Theses.AllAwaitingAsync(thesis.AgentId, thesis.ExpiresAt.AddDays(1), Ct);

        // Assert
        due.ShouldBeEmpty();
        (await fixture.Tables.ByAgent.GetEntityIfExistsAsync<TableEntity>(partition, row, cancellationToken: Ct)).HasValue.ShouldBeFalse();
        (await fixture.Tables.ByAgent.GetEntityIfExistsAsync<TableEntity>(partition, index, cancellationToken: Ct)).HasValue.ShouldBeFalse();
    }

    [Fact]
    public async Task GivenAStrayIndexRowOfAReviewedVersion_WhenItIsReadByPointAndThenListed_ThenOnlyTheListingRemovesIt()
    {
        // Arrange: a crash between the review's two deletions left the index row without its obligation row.
        await using StorageHarness storage = await fixture.CreateAsync();
        Thesis thesis = Samples.Thesis();
        await storage.Theses.PublishAsync(thesis, Samples.Hash("t"), Ct);
        await storage.Content.PublishRetrospectiveAsync(Samples.Retrospective(thesis.Ref, thesis.AgentId), Samples.Hash("r"), Ct);
        string partition = StorageKeys.ObjectPartition(thesis.AgentId);
        string index = StorageKeys.ObligationRow(thesis.ExpiresAt.UtcTicks, thesis.Ref);
        await fixture.Tables.ByAgent.UpsertEntityAsync(new TableEntity(partition, index) { ["th"] = $"{thesis.Id}:1" }, cancellationToken: Ct);
        DateTimeOffset after = thesis.ExpiresAt.AddDays(1);

        // Act
        RetrospectiveDue? read = await storage.Theses.GetAwaitingRetrospectiveAsync(thesis.Ref, after, Ct);
        bool keptByPointRead = (await fixture.Tables.ByAgent.GetEntityIfExistsAsync<TableEntity>(partition, index, cancellationToken: Ct)).HasValue;
        IReadOnlyList<RetrospectiveDue> listed = await storage.Theses.AllAwaitingAsync(thesis.AgentId, after, Ct);

        // Assert
        read.ShouldBeNull();
        keptByPointRead.ShouldBeTrue("a point read deletes by key only what it was listed through, and scans nothing");
        listed.ShouldBeEmpty();
        (await fixture.Tables.ByAgent.GetEntityIfExistsAsync<TableEntity>(partition, index, cancellationToken: Ct)).HasValue.ShouldBeFalse("the listing removes the stray it meets");
    }

    [Fact]
    public async Task GivenAnObligationProjectedBeforeTheIndexExisted_WhenTheIndexIsRepaired_ThenItIsListedOnce()
    {
        // Arrange: rewind a projected version to the shape before the obligation index: the row, no index row.
        await using StorageHarness storage = await fixture.CreateAsync();
        Thesis thesis = Samples.Thesis();
        await storage.Theses.PublishAsync(thesis, Samples.Hash("t"), Ct);
        string partition = StorageKeys.ObjectPartition(thesis.AgentId);
        await fixture.Tables.ByAgent.UpsertEntityAsync(
            new TableEntity(partition, StorageKeys.ThesisVersionRow(thesis.Ref)) { ["th"] = $"{thesis.Id}:1", ["x"] = thesis.ExpiresAt.UtcTicks, ["hx"] = true }, TableUpdateMode.Replace, Ct);
        await fixture.Tables.ByAgent.DeleteEntityAsync(partition, StorageKeys.ObligationRow(thesis.ExpiresAt.UtcTicks, thesis.Ref), cancellationToken: Ct);
        DateTimeOffset after = thesis.ExpiresAt.AddDays(1);
        IReadOnlyList<RetrospectiveDue> unindexed = await storage.Theses.AllAwaitingAsync(thesis.AgentId, after, Ct);

        // Act: the legacy read, which gates publishing until the index is rebuilt, finds it already.
        IReadOnlyList<RetrospectiveDue> legacy = await storage.Theses.ListAwaitingRetrospectiveUnindexedAsync(thesis.AgentId, after, Ct);
        await storage.Theses.RepairRetrospectiveIndexAsync(thesis.Ref, Ct);
        await storage.Theses.RepairRetrospectiveIndexAsync(thesis.Ref, Ct);

        // Assert
        unindexed.ShouldBeEmpty();
        legacy.ShouldBe([new RetrospectiveDue(thesis.Ref, RetroTrigger.Expiry, thesis.ExpiresAt)]);
        (await storage.Theses.AllAwaitingAsync(thesis.AgentId, after, Ct)).ShouldBe([new RetrospectiveDue(thesis.Ref, RetroTrigger.Expiry, thesis.ExpiresAt)]);
    }

    [Fact]
    public async Task GivenAStaleIndexRowLeftByAnUnindexedRow_WhenAnEarlierTriggerIsProjected_ThenTheVersionIsListedOnceAtTheEarlierTime()
    {
        // Arrange: an obligation row without the index flag, and an index row at its expiry.
        await using StorageHarness storage = await fixture.CreateAsync();
        Thesis thesis = Samples.Thesis();
        await storage.Theses.PublishAsync(thesis, Samples.Hash("t"), Ct);
        string partition = StorageKeys.ObjectPartition(thesis.AgentId);
        await fixture.Tables.ByAgent.UpsertEntityAsync(
            new TableEntity(partition, StorageKeys.ThesisVersionRow(thesis.Ref)) { ["th"] = $"{thesis.Id}:1", ["x"] = thesis.ExpiresAt.UtcTicks, ["hx"] = true }, TableUpdateMode.Replace, Ct);
        DateTimeOffset exit = Samples.Now.AddDays(2);

        // Act
        await storage.Theses.RecordExitAsync(thesis.Ref, exit, Ct);
        IReadOnlyList<RetrospectiveDue> due = await storage.Theses.AllAwaitingAsync(thesis.AgentId, thesis.ExpiresAt.AddDays(1), Ct);

        // Assert
        due.ShouldBe([new RetrospectiveDue(thesis.Ref, RetroTrigger.Exit, exit)]);
        (await fixture.Tables.ByAgent.GetEntityIfExistsAsync<TableEntity>(partition, StorageKeys.ObligationRow(thesis.ExpiresAt.UtcTicks, thesis.Ref), cancellationToken: Ct)).HasValue.ShouldBeFalse();
    }

    [Fact]
    public async Task GivenAnIndexRowReadJustBeforeALateKillMovedItEarlier_WhenItIsChecked_ThenTheVersionIsListedWithItsCurrentObligation()
    {
        // Arrange: the listing holds the index row at the expiry; meanwhile a late kill moved the obligation earlier, in
        // one transaction writing the earlier index row (already behind the scan, so not in it) and deleting this one.
        await using StorageHarness storage = await fixture.CreateAsync();
        Thesis thesis = Samples.Thesis();
        await storage.Theses.PublishAsync(thesis, Samples.Hash("t"), Ct);
        string partition = StorageKeys.ObjectPartition(thesis.AgentId);
        DateTimeOffset killed = Samples.Now.AddDays(1);
        await fixture.Tables.ByAgent.UpsertEntityAsync(
            new TableEntity(partition, StorageKeys.ThesisVersionRow(thesis.Ref)) { ["th"] = $"{thesis.Id}:1", ["x"] = thesis.ExpiresAt.UtcTicks, ["k"] = killed.UtcTicks, ["ix"] = true, ["hx"] = true, ["hk"] = true },
            TableUpdateMode.Replace,
            Ct);
        await fixture.Tables.ByAgent.DeleteEntityAsync(partition, StorageKeys.ObligationRow(killed.UtcTicks, thesis.Ref), cancellationToken: Ct);

        // Act
        IReadOnlyList<RetrospectiveDue> due = await storage.Theses.AllAwaitingAsync(thesis.AgentId, thesis.ExpiresAt.AddDays(1), Ct);

        // Assert: listed where the scan met it, not dropped on the assumption that its new key was already read.
        due.ShouldBe([new RetrospectiveDue(thesis.Ref, RetroTrigger.KillCriterionMet, killed)]);
    }

    [Fact]
    public async Task GivenAnObligationProjectedBeforeTheTriggerHistoryExisted_WhenItIsListed_ThenItsHistoryIsWrittenOnceVisibleFromTheRepair()
    {
        // Arrange: rewind a projected version to the Task 6a shape, an obligation row without history flags
        // and no history row.
        await using StorageHarness storage = await fixture.CreateAsync();
        Thesis thesis = Samples.Thesis();
        await storage.Theses.PublishAsync(thesis, Samples.Hash("t"), Ct);
        string partition = StorageKeys.ObjectPartition(thesis.AgentId);
        string row = StorageKeys.ThesisVersionRow(thesis.Ref);
        await fixture.Tables.ByAgent.UpsertEntityAsync(new TableEntity(partition, row) { ["th"] = $"{thesis.Id}:1", ["x"] = thesis.ExpiresAt.UtcTicks }, TableUpdateMode.Replace, Ct);
        await fixture.Tables.Theses.DeleteEntityAsync(StorageKeys.ObjectPartition(thesis.Id), StorageKeys.TriggerRow(1, RetroTrigger.Expiry), cancellationToken: Ct);
        IReadOnlyList<RetrospectiveTrigger> before = await storage.Theses.ListRetrospectiveTriggersAsync(thesis.Id, 1, Ct);
        DateTimeOffset rewound = (await fixture.Tables.ByAgent.GetEntityAsync<TableEntity>(partition, row, cancellationToken: Ct)).Value.Timestamp!.Value;
        await Task.Delay(TimeSpan.FromMilliseconds(20), Ct);

        // Act
        IReadOnlyList<RetrospectiveDue> due = await storage.Theses.AllAwaitingAsync(thesis.AgentId, thesis.ExpiresAt.AddDays(1), Ct);
        IReadOnlyList<RetrospectiveTrigger> repaired = await storage.Theses.ListRetrospectiveTriggersAsync(thesis.Id, 1, Ct);
        await Task.Delay(TimeSpan.FromMilliseconds(20), Ct);
        await storage.Theses.AllAwaitingAsync(thesis.AgentId, thesis.ExpiresAt.AddDays(1), Ct);
        IReadOnlyList<RetrospectiveTrigger> again = await storage.Theses.ListRetrospectiveTriggersAsync(thesis.Id, 1, Ct);

        // Assert
        before.ShouldBeEmpty();
        due.ShouldBe([new RetrospectiveDue(thesis.Ref, RetroTrigger.Expiry, thesis.ExpiresAt)]);
        RetrospectiveTrigger expiry = repaired.ShouldHaveSingleItem();
        expiry.Trigger.ShouldBe(RetroTrigger.Expiry);
        expiry.At.ShouldBe(thesis.ExpiresAt);
        expiry.VisibleAt.ShouldBeGreaterThan(rewound);
        again.ShouldBe(repaired);
        (await fixture.Tables.ByAgent.GetEntityAsync<TableEntity>(partition, row, cancellationToken: Ct)).Value.GetBoolean("hx").ShouldBe(true);
    }

    [Fact]
    public async Task GivenAKillVerdictWhoseProjectionWasLost_WhenTheVerdictIsRecordedAgain_ThenTheKillIsVisibleFromTheRepairNotFromThePublication()
    {
        // Arrange: the verdict row landed, then the process stopped before the kill was projected.
        await using StorageHarness storage = await fixture.CreateAsync();
        Thesis thesis = Samples.Thesis();
        await storage.Theses.PublishAsync(thesis, Samples.Hash("t"), Ct);
        ClaimResolution kill = new(thesis.KillCriteria.Single().Id, thesis.Ref, Verdict.Supported, Samples.Now.AddDays(4), null, null);
        await storage.Theses.TryRecordResolutionAsync(kill, Ct);
        string partition = StorageKeys.ObjectPartition(thesis.AgentId);
        string row = StorageKeys.ThesisVersionRow(thesis.Ref);
        await fixture.Tables.ByAgent.UpsertEntityAsync(new TableEntity(partition, row) { ["th"] = $"{thesis.Id}:1", ["x"] = thesis.ExpiresAt.UtcTicks, ["hx"] = true }, TableUpdateMode.Replace, Ct);
        await fixture.Tables.Theses.DeleteEntityAsync(StorageKeys.ObjectPartition(thesis.Id), StorageKeys.TriggerRow(1, RetroTrigger.KillCriterionMet), cancellationToken: Ct);
        DateTimeOffset lost = (await fixture.Tables.ByAgent.GetEntityAsync<TableEntity>(partition, row, cancellationToken: Ct)).Value.Timestamp!.Value;
        await Task.Delay(TimeSpan.FromMilliseconds(20), Ct);

        // Act: the resolution worker's replay records the same verdict again.
        bool recorded = await storage.Theses.TryRecordResolutionAsync(kill, Ct);
        IReadOnlyList<RetrospectiveTrigger> history = await storage.Theses.ListRetrospectiveTriggersAsync(thesis.Id, 1, Ct);

        // Assert
        recorded.ShouldBeFalse();
        RetrospectiveTrigger killed = history.Single(t => t.Trigger == RetroTrigger.KillCriterionMet);
        killed.At.ShouldBe(kill.ResolvedAt);
        killed.VisibleAt.ShouldBeGreaterThan(lost);
        killed.VisibleAt.ShouldBeGreaterThan(history.Single(t => t.Trigger == RetroTrigger.Expiry).VisibleAt);
        (await storage.Theses.AllAwaitingAsync(thesis.AgentId, kill.ResolvedAt.AddDays(1), Ct)).ShouldBe([new RetrospectiveDue(thesis.Ref, RetroTrigger.KillCriterionMet, kill.ResolvedAt)]);
    }

    [Fact]
    public async Task GivenTheObligationWriteFailsDuringAKillProjection_WhenTheHistoryIsRead_ThenNoKillIsInItUntilTheReplayWritesTheObligationFirst()
    {
        // Arrange: the verdict is stored, then every ByAgent request fails, so the kill's obligation is not written.
        await using StorageHarness storage = await fixture.CreateAsync();
        Thesis thesis = Samples.Thesis();
        await storage.Theses.PublishAsync(thesis, Samples.Hash("t"), Ct);
        ClaimResolution kill = new(thesis.KillCriteria.Single().Id, thesis.Ref, Verdict.Supported, Samples.Now.AddDays(4), null, null);
        (TableServiceClient faulty, _) = FaultPolicy.Client(fixture.ConnectionString, fixture.Prefix + TableNames.ByAgent, FaultPolicy.ServiceUnavailable);
        await Should.ThrowAsync<RequestFailedException>(() => new AzureThesisStore(new StorageTables(faulty, fixture.Prefix)).TryRecordResolutionAsync(kill, Ct));

        // Act
        IReadOnlyList<RetrospectiveTrigger> afterFailure = await storage.Theses.ListRetrospectiveTriggersAsync(thesis.Id, 1, Ct);
        await storage.Theses.TryRecordResolutionAsync(kill, Ct);
        TableEntity obligation = (await fixture.Tables.ByAgent.GetEntityAsync<TableEntity>(StorageKeys.ObjectPartition(thesis.AgentId), StorageKeys.ThesisVersionRow(thesis.Ref), cancellationToken: Ct)).Value;
        IReadOnlyList<RetrospectiveTrigger> afterReplay = await storage.Theses.ListRetrospectiveTriggersAsync(thesis.Id, 1, Ct);

        // Assert: a history row is never readable before the obligation that leads a reader to it.
        afterFailure.Select(t => t.Trigger).ShouldBe([RetroTrigger.Expiry]);
        obligation.GetInt64("k").ShouldBe(kill.ResolvedAt.UtcTicks);
        obligation.GetBoolean("hk").ShouldBe(true);
        afterReplay.Select(t => t.Trigger).ShouldBe([RetroTrigger.Expiry, RetroTrigger.KillCriterionMet]);
    }

    [Fact]
    public async Task GivenTriggersRecordedNowAndBeforeTheLog_WhenTheLogIsReadAndRepaired_ThenEachHistoryRowHasOneEntryAtItsOwnTime()
    {
        // Arrange: a published version (its expiry is logged at publication), and its kill stored as a history row of
        // the shape written before the log existed: no log entry, no logged time.
        await using StorageHarness storage = await fixture.CreateAsync();
        Thesis thesis = Samples.Thesis();
        await storage.Theses.PublishAsync(thesis, Samples.Hash("t"), Ct);
        ClaimResolution kill = new(thesis.KillCriteria.Single().Id, thesis.Ref, Verdict.Supported, Samples.Now.AddDays(4), null, null);
        await storage.Theses.TryRecordResolutionAsync(kill, Ct);
        string history = StorageKeys.ObjectPartition(thesis.Id);
        string killRow = StorageKeys.TriggerRow(1, RetroTrigger.KillCriterionMet);
        await fixture.Tables.Theses.UpsertEntityAsync(new TableEntity(history, killRow) { ["t"] = kill.ResolvedAt.UtcTicks }, TableUpdateMode.Replace, Ct);
        string agent = StorageKeys.ObjectPartition(thesis.AgentId);
        foreach (TableEntity row in fixture.Tables.ByAgent.Query<TableEntity>(
            TableClient.CreateQueryFilter($"PartitionKey eq {agent} and RowKey ge {StorageKeys.RetrospectiveLogPrefix} and RowKey lt {"rl;"}"), cancellationToken: Ct))
        {
            if (row.GetInt32("g") == (int)RetroTrigger.KillCriterionMet)
            {
                await fixture.Tables.ByAgent.DeleteEntityAsync(row.PartitionKey, row.RowKey, cancellationToken: Ct);
            }
        }

        DateTimeOffset written = (await fixture.Tables.Theses.GetEntityAsync<TableEntity>(history, killRow, cancellationToken: Ct)).Value.Timestamp!.Value;

        // Act
        IReadOnlyList<RetrospectiveLogEntry> before = await LogAsync(storage, thesis);
        await storage.Theses.RepairRetrospectiveLogAsync(thesis.Ref, Ct);
        await storage.Theses.RepairRetrospectiveLogAsync(thesis.Ref, Ct);
        IReadOnlyList<RetrospectiveLogEntry> after = await LogAsync(storage, thesis);
        IReadOnlyList<RetrospectiveTrigger> triggers = await storage.Theses.ListRetrospectiveTriggersAsync(thesis.Id, 1, Ct);

        // Assert: one entry per history row, keyed at the time the history row reads as logged, in key order.
        before.Select(e => e.Trigger).ShouldBe([RetroTrigger.Expiry]);
        before[0].LoggedAt.ShouldBeGreaterThanOrEqualTo(thesis.ExpiresAt, "an expiry is logged no earlier than it falls due");
        after.Count.ShouldBe(2);
        after.Select(e => e.Key).ShouldBe(after.Select(e => e.Key).Order(StringComparer.Ordinal));
        RetrospectiveLogEntry killed = after.Single(e => e.Trigger == RetroTrigger.KillCriterionMet);
        killed.At.ShouldBe(kill.ResolvedAt);
        killed.LoggedAt.ShouldBe(kill.ResolvedAt > written ? kill.ResolvedAt : written, "a backfilled entry keeps the history row's original time");
        foreach (RetrospectiveTrigger trigger in triggers)
        {
            after.ShouldContain(e => e.Trigger == trigger.Trigger && e.LoggedAt == trigger.Logged);
        }
    }

    [Fact]
    public async Task GivenADecisionLandingWhileAnAsOfTallyReadsItsLaterRows_WhenTheTallyIsRead_ThenItIsReadAgainAndCountsOnlyWhatPrecedesAsOf()
    {
        // Arrange: one decision before the as-of time and one after; the as-of read's second request (the later rows) is
        // held while another decision after the as-of time lands.
        QxId learning = Samples.NewId();
        DateTimeOffset asOf = Samples.Now;
        AzureLearningEvidenceStore store = new(fixture.Tables);
        await store.ApplyAsync(Decision(learning, asOf.AddDays(-1)), Ct);
        await store.ApplyAsync(Decision(learning, asOf.AddDays(1)), Ct);
        LearningEvidenceTally expected = (await store.GetTallyAsync(learning, "CTX", asOf, Ct))!;
        (TableServiceClient gated, NthRequestGate gate) = NthRequestGate.Client(fixture.ConnectionString, fixture.Prefix + TableNames.Aggregates, 2);
        AzureLearningEvidenceStore reading = new(new StorageTables(gated, fixture.Prefix));

        // Act
        Task<LearningEvidenceTally?> read = reading.GetTallyAsync(learning, "CTX", asOf, Ct);
        await gate.Reached.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await store.ApplyAsync(Decision(learning, asOf.AddDays(2)), Ct);
        gate.Release();
        LearningEvidenceTally? tally = await read;

        // Assert
        tally.ShouldNotBeNull().Owners.ShouldBe(expected.Owners);
        tally.ShouldBe((await store.GetTallyAsync(learning, "CTX", asOf, Ct))!);
    }

    private static EvidenceDecision Decision(QxId learning, DateTimeOffset at) =>
        new(learning, "CTX", Samples.NewId(), EdgeType.DerivedFrom, Samples.NewId(), InstrumentRef.Create("NYSE", "KO"), 8_105, at, true, 1);

    private static async Task<IReadOnlyList<RetrospectiveLogEntry>> LogAsync(StorageHarness storage, Thesis thesis) =>
        (await storage.Theses.ListRetrospectiveLogAsync(thesis.AgentId, RetrospectiveLogEntry.KeyFrom(DateTimeOffset.MinValue), DateTimeOffset.MaxValue.AddDays(-1), 50, null, Ct)).Items;

    [Fact]
    public async Task GivenAMissingTable_WhenInsertingIfAbsent_ThenTheFaultPropagatesInsteadOfReadingAsAlreadyExists()
    {
        // Only 409 EntityAlreadyExists means "exists"; a missing table (404 TableNotFound) is a fault.
        StorageTables missing = new(fixture.Clients.Tables, "missing" + Samples.Unique(8));
        NodeRef target = new(NodeType.Thesis, Samples.NewId());

        RequestFailedException error = await Should.ThrowAsync<RequestFailedException>(() => new AzureEndorsementStore(missing).TryAddAsync(Samples.Endorsement(target), Ct));
        error.Status.ShouldBe(404);
    }

    [Fact]
    public async Task GivenTransactionsThatLoseARaceOrHitAMissingTable_WhenSubmitted_ThenOnlyTheLostRacesReadAsFalse()
    {
        // Arrange
        TableClient table = fixture.Tables.Jobs;
        string partition = "submit" + Samples.Unique(8);
        TableEntity stored = new(partition, "a");
        await table.AddEntityAsync(stored, Ct);
        TableEntity current = (await table.GetEntityAsync<TableEntity>(partition, "a", cancellationToken: Ct)).Value;
        await table.UpdateEntityAsync(new TableEntity(partition, "a") { ["v"] = 1 }, current.ETag, TableUpdateMode.Merge, Ct);
        TableClient missing = fixture.Clients.Tables.GetTableClient("missing" + Samples.Unique(8));

        // Act
        bool exists = await table.TrySubmitAsync([new TableTransactionAction(TableTransactionActionType.Add, new TableEntity(partition, "a"))], Ct);
        bool stale = await table.TrySubmitAsync([new TableTransactionAction(TableTransactionActionType.UpdateMerge, new TableEntity(partition, "a"), current.ETag)], Ct);
        bool gone = await table.TrySubmitAsync([new TableTransactionAction(TableTransactionActionType.UpdateMerge, new TableEntity(partition, "b"), ETag.All)], Ct);
        RequestFailedException outage = await Should.ThrowAsync<RequestFailedException>(
            () => missing.TrySubmitAsync([new TableTransactionAction(TableTransactionActionType.Add, new TableEntity(partition, "a"))], Ct));

        // Assert
        (exists, stale, gone).ShouldBe((false, false, false));
        outage.Status.ShouldBe(404, "a missing table is an outage, never a lost race");
    }

    [Fact]
    public async Task GivenTalliesThatDisagreeWithTheirContributionRows_WhenRecounted_ThenTheyAreRebuiltFromTheRows()
    {
        // Arrange: two agents' contributions on one instrument, then the agent's total, one agent's row there and the
        // instrument's total overwritten with wrong figures, as a lost or damaged write would leave them.
        AzureTrackRecordStore store = new(fixture.Tables);
        InstrumentRef instrument = InstrumentRef.Create("NYSE", "R" + Samples.Unique(4).ToUpperInvariant());
        QxId agent = Samples.NewId();
        QxId other = Samples.NewId();
        ClaimContribution hit = ClaimContribution.Full(Verdict.Supported, new Probability(7_000));
        ClaimContribution weighted = new(Verdict.Rejected, new Probability(4_000), 700);
        VersionRef thesis = new(Samples.NewId(), 1);
        await store.ApplyToAgentAsync(agent, thesis, Samples.NewId(), hit, Ct);
        await store.ApplyToAgentAsync(agent, thesis, Samples.NewId(), weighted, Ct);
        await store.ApplyToInstrumentAsync(instrument, agent, thesis, Samples.NewId(), hit, false, 1, Ct);
        await store.ApplyToInstrumentAsync(instrument, other, new VersionRef(Samples.NewId(), 1), Samples.NewId(), weighted, false, 1, Ct);
        ResolutionTally agentTally = await store.GetAgentAsync(agent, Ct);
        ResolutionTally instrumentTally = await store.GetInstrumentAsync(instrument, Ct);
        string instrumentPartition = $"tr:i:{StorageKeys.InstrumentPartition(instrument)}";
        await Overwrite($"tr:a:{agent}", "total");
        await Overwrite(instrumentPartition, $"ag:{agent}", ("h", false), ("g", 1L));
        await Overwrite(instrumentPartition, "total");
        (await store.GetAgentAsync(agent, Ct)).ShouldNotBe(agentTally);

        // Act
        AggregateWrite agentRecount = await store.RecountAgentAsync(agent, "pass-1", Ct);
        AggregateWrite instrumentRecount = await store.RecountInstrumentAsync(instrument, "pass-1", Ct);

        // Assert
        agentRecount.ShouldBe(AggregateWrite.Applied);
        instrumentRecount.ShouldBe(AggregateWrite.Applied);
        (await store.GetAgentAsync(agent, Ct)).ShouldBe(agentTally);
        (await store.GetInstrumentAsync(instrument, Ct)).ShouldBe(instrumentTally);
        (await store.RecountAgentAsync(agent, "pass-2", Ct)).ShouldBe(AggregateWrite.Unchanged);
        (await store.RecountInstrumentAsync(instrument, "pass-2", Ct)).ShouldBe(AggregateWrite.Unchanged);
    }

    [Fact]
    public async Task GivenTalliesWhoseColumnsAreNotAValidTally_WhenRecounted_ThenTheyAreReplacedFromTheRowsButAMalformedSourceRowStillFails()
    {
        // Arrange: supported weight with no matching bins, on the agent's total, the agent's row on the instrument and
        // the instrument's total; and, on another agent, a contribution row with no verdict.
        AzureTrackRecordStore store = new(fixture.Tables);
        InstrumentRef instrument = InstrumentRef.Create("NYSE", "V" + Samples.Unique(4).ToUpperInvariant());
        QxId agent = Samples.NewId();
        VersionRef thesis = new(Samples.NewId(), 1);
        ClaimContribution hit = ClaimContribution.Full(Verdict.Supported, new Probability(7_000));
        await store.ApplyToAgentAsync(agent, thesis, Samples.NewId(), hit, Ct);
        await store.ApplyToInstrumentAsync(instrument, agent, thesis, Samples.NewId(), hit, false, 1, Ct);
        ResolutionTally agentTally = await store.GetAgentAsync(agent, Ct);
        ResolutionTally instrumentTally = await store.GetInstrumentAsync(instrument, Ct);
        string instrumentPartition = $"tr:i:{StorageKeys.InstrumentPartition(instrument)}";
        await Overwrite($"tr:a:{agent}", "total", ("s", 50_000L));
        await Overwrite(instrumentPartition, $"ag:{agent}", ("h", false), ("g", 1L), ("s", 50_000L));
        await Overwrite(instrumentPartition, "total", ("s", 50_000L));
        await Should.ThrowAsync<ArgumentException>(() => store.GetAgentAsync(agent, Ct));
        QxId broken = Samples.NewId();
        QxId brokenClaim = Samples.NewId();
        await store.ApplyToAgentAsync(broken, thesis, brokenClaim, hit, Ct);
        TableEntity source = (await fixture.Tables.Aggregates.GetEntityAsync<TableEntity>($"tr:a:{broken}", $"m:{thesis.Id}:{thesis.Version:D6}:{brokenClaim}", cancellationToken: Ct)).Value;
        source.Remove("v");
        await fixture.Tables.Aggregates.UpsertEntityAsync(source, TableUpdateMode.Replace, Ct);

        // Act
        AggregateWrite agentRecount = await store.RecountAgentAsync(agent, "pass-1", Ct);
        AggregateWrite instrumentRecount = await store.RecountInstrumentAsync(instrument, "pass-1", Ct);

        // Assert
        agentRecount.ShouldBe(AggregateWrite.Applied);
        instrumentRecount.ShouldBe(AggregateWrite.Applied);
        (await store.GetAgentAsync(agent, Ct)).ShouldBe(agentTally);
        (await store.GetInstrumentAsync(instrument, Ct)).ShouldBe(instrumentTally);
        await Should.ThrowAsync<InvalidDataException>(() => store.RecountAgentAsync(broken, "pass-1", Ct));
    }

    [Fact]
    public async Task GivenAnInstrumentTotalBelowAnAgentRowThatAlsoNeedsCorrecting_WhenRecounted_ThenBothAreRebuiltFromTheRows()
    {
        // Arrange: an agent row that counts a contribution row since lost, and an instrument total lost entirely, so the
        // total is below the agent's row: moving the total by the agent's difference cannot work.
        AzureTrackRecordStore store = new(fixture.Tables);
        InstrumentRef instrument = InstrumentRef.Create("NYSE", "T" + Samples.Unique(4).ToUpperInvariant());
        QxId agent = Samples.NewId();
        VersionRef thesis = new(Samples.NewId(), 1);
        QxId lost = Samples.NewId();
        ClaimContribution hit = ClaimContribution.Full(Verdict.Supported, new Probability(7_000));
        ClaimContribution miss = ClaimContribution.Full(Verdict.Rejected, new Probability(3_000));
        await store.ApplyToInstrumentAsync(instrument, agent, thesis, Samples.NewId(), hit, false, 1, Ct);
        await store.ApplyToInstrumentAsync(instrument, agent, thesis, lost, miss, false, 1, Ct);
        string partition = $"tr:i:{StorageKeys.InstrumentPartition(instrument)}";
        await fixture.Tables.Aggregates.DeleteEntityAsync(partition, $"m:{agent}:{thesis.Id}:{thesis.Version:D6}:{lost}", cancellationToken: Ct);
        await Overwrite(partition, "total");

        // Act
        AggregateWrite recounted = await store.RecountInstrumentAsync(instrument, "pass-1", Ct);

        // Assert
        recounted.ShouldBe(AggregateWrite.Applied);
        (await store.GetInstrumentAsync(instrument, Ct)).ShouldBe(ResolutionTally.Of([hit]));
    }

    [Fact]
    public async Task GivenAnAgentRowLostOnAnInstrument_WhenRecounted_ThenTheAgentIsFoundFromItsContributionRows()
    {
        // Arrange: two agents' contributions on one instrument, then one agent's row there lost with the total.
        AzureTrackRecordStore store = new(fixture.Tables);
        InstrumentRef instrument = InstrumentRef.Create("NYSE", "L" + Samples.Unique(4).ToUpperInvariant());
        QxId agent = Samples.NewId();
        QxId other = Samples.NewId();
        ClaimContribution hit = ClaimContribution.Full(Verdict.Supported, new Probability(7_000));
        ClaimContribution miss = ClaimContribution.Full(Verdict.Rejected, new Probability(3_000));
        await store.ApplyToInstrumentAsync(instrument, agent, new VersionRef(Samples.NewId(), 1), Samples.NewId(), hit, false, 1, Ct);
        await store.ApplyToInstrumentAsync(instrument, other, new VersionRef(Samples.NewId(), 1), Samples.NewId(), miss, false, 1, Ct);
        ResolutionTally before = await store.GetInstrumentAsync(instrument, Ct);
        string partition = $"tr:i:{StorageKeys.InstrumentPartition(instrument)}";
        await fixture.Tables.Aggregates.DeleteEntityAsync(partition, $"ag:{agent}", cancellationToken: Ct);
        await Overwrite(partition, "total");

        // Act
        AggregateWrite recounted = await store.RecountInstrumentAsync(instrument, "pass-1", Ct);

        // Assert
        recounted.ShouldBe(AggregateWrite.Applied);
        (await store.GetInstrumentAsync(instrument, Ct)).ShouldBe(before);
        (await fixture.Tables.Aggregates.GetEntityIfExistsAsync<TableEntity>(partition, $"ag:{agent}", cancellationToken: Ct)).HasValue.ShouldBeTrue();
    }

    [Fact]
    public async Task GivenATallyRecountedInAPass_WhenRecountedAgainInThatPass_ThenItIsNotReadAgainUntilTheNextPass()
    {
        // Arrange: recounted once in a pass, then damaged by hand.
        AzureTrackRecordStore store = new(fixture.Tables);
        QxId agent = Samples.NewId();
        ClaimContribution hit = ClaimContribution.Full(Verdict.Supported, new Probability(7_000));
        await store.ApplyToAgentAsync(agent, new VersionRef(Samples.NewId(), 1), Samples.NewId(), hit, Ct);
        (await store.RecountAgentAsync(agent, "pass-1", Ct)).ShouldBe(AggregateWrite.Unchanged);
        await store.ApplyToAgentAsync(agent, new VersionRef(Samples.NewId(), 1), Samples.NewId(), hit, Ct);
        await Overwrite($"tr:a:{agent}", "total", ("rp", "pass-1"));

        // Act
        AggregateWrite samePass = await store.RecountAgentAsync(agent, "pass-1", Ct);
        ResolutionTally afterSamePass = await store.GetAgentAsync(agent, Ct);
        AggregateWrite nextPass = await store.RecountAgentAsync(agent, "pass-2", Ct);

        // Assert
        samePass.ShouldBe(AggregateWrite.Unchanged);
        afterSamePass.ShouldBe(ResolutionTally.Empty);
        nextPass.ShouldBe(AggregateWrite.Applied);
        (await store.GetAgentAsync(agent, Ct)).ShouldBe(ResolutionTally.Of([hit, hit]));
    }

    private static readonly string[] TallyColumnNames =
        ["s", "r", "i", .. Enumerable.Range(0, ResolutionTally.BinCount).SelectMany(n => new[] { $"d{n}", $"s{n}", $"p{n}" })];

    // Replaces a tally row with an empty tally (and the given extra columns).
    private async Task Overwrite(string partition, string row, params (string Name, object Value)[] extra)
    {
        TableEntity entity = new(partition, row);
        foreach (string column in TallyColumnNames)
        {
            entity[column] = 0L;
        }

        foreach ((string name, object value) in extra)
        {
            entity[name] = value;
        }

        await fixture.Tables.Aggregates.UpsertEntityAsync(entity, TableUpdateMode.Replace, Ct);
    }

    private static IEnumerable<string> Partitions(Context context) =>
        Enum.GetValues<ContextDimension>().SelectMany(d => context[d].Select(tag => StorageKeys.ContextTagPartition(d, tag)));

    private async Task<int> AgentCountAsync(QxId agent) =>
        (await new AzureQuotaStore(fixture.Tables).TryConsumeAsync(agent, Samples.NewId(), QuotaKind.Theses, WindowStart, WindowStart.AddDays(1), 0, null, Ct)).AgentUsed;

    /// <summary>A log over its own container and a fake clock at 2026-06-01 14:30 UTC.</summary>
    private sealed class LogScope : IAsyncDisposable
    {
        private LogScope(BlobContainerClient container, FakeTimeProvider clock, AzureTransparencyLog log)
        {
            Container = container;
            Clock = clock;
            Log = log;
        }

        public BlobContainerClient Container { get; }

        public FakeTimeProvider Clock { get; }

        public AzureTransparencyLog Log { get; }

        public long Hour { get; } = Samples.Now.ToUnixTimeSeconds() / 3600;

        public static async Task<LogScope> CreateAsync(AzuriteFixture fixture, AzureTransparencyLogOptions options)
        {
            BlobContainerClient container = fixture.Clients.Blobs.GetBlobContainerClient(fixture.Prefix.ToLowerInvariant() + "log" + Samples.Unique(10));
            await container.CreateIfNotExistsAsync(cancellationToken: TestContext.Current.CancellationToken);
            FakeTimeProvider clock = new(Samples.Now);
            return new LogScope(container, clock, new AzureTransparencyLog(container, fixture.Tables, clock, options));
        }

        public async ValueTask DisposeAsync() => await Container.DeleteIfExistsAsync();
    }
}
