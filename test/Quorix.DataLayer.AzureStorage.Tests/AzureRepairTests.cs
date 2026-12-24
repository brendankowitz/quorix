// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure;
using Azure.Core;
using Azure.Data.Tables;
using Azure.Storage.Blobs;
using Azure.Storage.Queues;
using Azure.Storage.Queues.Models;
using Microsoft.Extensions.Time.Testing;
using Quorix.DataLayer.AzureStorage.Mapping;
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

namespace Quorix.DataLayer.AzureStorage.Tests;

/// <summary>Crash, fault and repair behaviour of the Azure stores, injected through the SDK pipeline.</summary>
public sealed class AzureRepairTests(AzuriteFixture fixture)
{
    private static readonly DateTimeOffset WindowStart = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenAClaim_WhenItsVersionIsFound_ThenTheLookupRowIsEnoughAndTheVersionRowsAnswerWithoutIt(bool lookup)
    {
        // Arrange: only one of the two ways to find the claim is left. The thesis stays damaged, so its instrument is its
        // own: other tests list the sample one's theses.
        AzureThesisStore store = new(fixture.Tables);
        Thesis thesis = Samples.Thesis(instrument: InstrumentRef.Create("NYSE", "Z" + Samples.Unique(6).ToUpperInvariant()));
        await store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        string removed = lookup ? StorageKeys.ClaimRow(1, 0) : StorageKeys.ClaimVersionRow(thesis.Claims[0].Id);
        (await fixture.Tables.Theses.DeleteEntityAsync(StorageKeys.ObjectPartition(thesis.Id), removed, ETag.All, Ct)).Status.ShouldBe(204);

        // Act and assert; publishing again, as a replay does, brings the lookup row back (finding the claim may have, too).
        (await store.FindClaimVersionAsync(thesis.Id, thesis.Claims[0].Id, Ct)).ShouldBe(thesis.Ref);
        await fixture.Tables.Theses.DeleteEntityAsync(StorageKeys.ObjectPartition(thesis.Id), StorageKeys.ClaimVersionRow(thesis.Claims[0].Id), ETag.All, Ct);
        (await store.PublishAsync(thesis, Samples.Hash("v1"), Ct)).ShouldBe(WriteOutcome.AlreadyExists);
        (await fixture.Tables.Theses.GetEntityIfExistsAsync<TableEntity>(StorageKeys.ObjectPartition(thesis.Id), StorageKeys.ClaimVersionRow(thesis.Claims[0].Id), cancellationToken: Ct)).HasValue.ShouldBeTrue();
    }

    [Fact]
    public async Task GivenAClaimStoredBeforeItsLookupRow_WhenItsVersionIsFoundTwice_ThenTheVersionsAreScannedOnce()
    {
        // Arrange
        AzureThesisStore store = new(fixture.Tables);
        Thesis thesis = Samples.Thesis();
        await store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        await fixture.Tables.Theses.DeleteEntityAsync(StorageKeys.ObjectPartition(thesis.Id), StorageKeys.ClaimVersionRow(thesis.Claims[0].Id), ETag.All, Ct);
        RequestProbe probe = new();
        AzureThesisStore probed = new(probe.Tables(fixture));

        // Act
        VersionRef? first = await probed.FindClaimVersionAsync(thesis.Id, thesis.Claims[0].Id, Ct);
        int scansOfTheFirst = probe.Requests.Count(r => r.Contains("$filter", StringComparison.Ordinal));
        VersionRef? second = await probed.FindClaimVersionAsync(thesis.Id, thesis.Claims[0].Id, Ct);

        // Assert
        (first, second).ShouldBe((thesis.Ref, thesis.Ref));
        scansOfTheFirst.ShouldBe(1);
        probe.Requests.Count(r => r.Contains("$filter", StringComparison.Ordinal)).ShouldBe(1);
    }

    [Fact]
    public async Task GivenTheOwnerQuotaStepFails_WhenConsuming_ThenTheAgentUnitIsGivenBackAndTheErrorSurfaces()
    {
        // Arrange: Owners requests fail with a 503 after the agent counter has moved.
        (TableServiceClient faulty, FaultPolicy policy) = FaultPolicy.Client(fixture.ConnectionString, fixture.Prefix + TableNames.Owners, FaultPolicy.ServiceUnavailable);
        AzureQuotaStore store = new(new StorageTables(faulty, fixture.Prefix));
        QxId agent = Samples.NewId();

        // Act
        RequestFailedException error = await Should.ThrowAsync<RequestFailedException>(
            () => store.TryConsumeAsync(agent, Samples.NewId(), QuotaKind.Theses, WindowStart, WindowStart.AddDays(1), 5, 5, null, Ct));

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
            () => store.TryConsumeAsync(agent, Samples.NewId(), QuotaKind.Theses, WindowStart, WindowStart.AddDays(1), 5, 5, null, cancel.Token));

        // Assert
        (await AgentCountAsync(agent)).ShouldBe(0);
    }

    [Theory]
    [InlineData(TableNames.Owners, 1, 1, 0)] // before the owner's counter is read
    [InlineData(NthRequestGate.Batch, 2, 1, 0)] // before the owner's unit is taken
    [InlineData(NthRequestGate.Batch, 3, 1, 1)] // before the charge is settled
    [InlineData(NthRequestGate.Batch, 1, 0, 0)] // before the agent's unit is taken
    public async Task GivenAChargeThatStoppedPartWay_WhenItIsRepeatedAtTheLimit_ThenItTakesOnlyWhatIsMissing(string table, int request, int agentHeld, int ownerHeld)
    {
        // Arrange: the nth request to the table fails, as when the process stops there.
        int seen = 0;
        (TableServiceClient faulty, _) = FaultPolicy.Client(fixture.ConnectionString, table == NthRequestGate.Batch ? table : fixture.Prefix + table, () =>
        {
            if (++seen == request)
            {
                FaultPolicy.ServiceUnavailable();
            }
        });
        QxId agent = Samples.NewId();
        QxId owner = Samples.NewId();
        Guid charge = Guid.NewGuid();
        await Should.ThrowAsync<RequestFailedException>(() => ChargeAsync(new StorageTables(faulty, fixture.Prefix), agent, owner, charge));
        (int, int) held = await UsedAsync(agent, owner);

        // Act
        QuotaDecision repeated = await ChargeAsync(fixture.Tables, agent, owner, charge);
        QuotaDecision again = await ChargeAsync(fixture.Tables, agent, owner, charge);

        // Assert
        held.ShouldBe((agentHeld, ownerHeld));
        repeated.Allowed.ShouldBeTrue();
        again.Allowed.ShouldBeTrue();
        (await UsedAsync(agent, owner)).ShouldBe((1, 1));
    }

    [Fact]
    public async Task GivenAnAttemptStillAtTheOwnerStep_WhenARetryInAFullWindowGivesTheAgentUnitBack_ThenTheAttemptTakesItAgain()
    {
        // Arrange: the first attempt holds the agent's unit; the retry meets a full owner counter in the next window.
        (TableServiceClient slow, NthRequestGate gate) = NthRequestGate.Client(fixture.ConnectionString, fixture.Prefix + TableNames.Owners, 1);
        QxId agent = Samples.NewId();
        QxId owner = Samples.NewId();
        Guid charge = Guid.NewGuid();
        await ChargeAsync(fixture.Tables, Samples.NewId(), owner, Guid.NewGuid(), WindowStart.AddDays(1));
        Task<QuotaDecision> first = ChargeAsync(new StorageTables(slow, fixture.Prefix), agent, owner, charge);
        await gate.Reached.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        // Act
        QuotaDecision retry = await ChargeAsync(fixture.Tables, agent, owner, charge, WindowStart.AddDays(1));
        (int, int) givenBack = await UsedAsync(agent, owner);
        gate.Release();
        QuotaDecision finished = await first;

        // Assert
        retry.RefusedBy.ShouldBe(QuotaSubject.Owner);
        givenBack.ShouldBe((0, 0));
        finished.Allowed.ShouldBeTrue();
        (await UsedAsync(agent, owner)).ShouldBe((1, 1));
    }

    [Fact]
    public async Task GivenStorageThatAnswersMissingPropertiesAsNull_WhenExpiredRecordsArePurged_ThenOneThatHoldsAChargeIsKept()
    {
        // Arrange
        TableClientOptions options = new();
        options.AddPolicy(new MissingAsNull("c", "w", "q"), HttpPipelinePosition.PerCall);
        AzureIdempotencyStore store = new(new StorageTables(new TableServiceClient(fixture.ConnectionString, options), fixture.Prefix));
        QxId agent = Samples.NewId();
        IdempotencyRecord charged = new(agent, Samples.Hash("charged"), Samples.Hash("request"), Samples.Now, Samples.Now.AddMinutes(5)) { ChargeId = Guid.NewGuid() };
        await store.TryStartAsync(charged, Samples.Now, Ct);
        await store.TryStartAsync(new IdempotencyRecord(agent, Samples.Hash("plain"), Samples.Hash("request"), Samples.Now, Samples.Now.AddMinutes(5)), Samples.Now, Ct);

        // Act
        int purged = await store.PurgeExpiredAsync(agent, Samples.Now.AddHours(1), Ct);

        // Assert
        purged.ShouldBe(1);
        IdempotencyStart retry = await store.TryStartAsync(charged with { StartedAt = Samples.Now.AddHours(1), ExpiresAt = Samples.Now.AddHours(2), ChargeId = Guid.NewGuid() }, Samples.Now.AddHours(1), Ct);
        retry.Record.Value.ChargeId.ShouldBe(charged.ChargeId);
    }

    [Fact]
    public async Task GivenAnAttemptWhoseAgentUnitWasGivenBackAndUsedByAnother_WhenItTakesTheOwnersUnit_ThenTheNextAttemptUsesThatUnit()
    {
        // Arrange: the first attempt is held before it takes the owner's unit. A retry meets a full owner counter in the next
        // window and gives the agent's unit back, and another charge of the agent takes its place.
        (TableServiceClient slow, NthRequestGate gate) = NthRequestGate.Client(fixture.ConnectionString, NthRequestGate.Batch, 2);
        (QxId agent, QxId owner) = (Samples.NewId(), Samples.NewId());
        Guid charge = Guid.NewGuid();
        await ChargeAsync(fixture.Tables, Samples.NewId(), owner, Guid.NewGuid(), WindowStart.AddDays(1));
        Task<QuotaDecision> first = ChargeAsync(new StorageTables(slow, fixture.Prefix), agent, owner, charge);
        await gate.Reached.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await ChargeAsync(fixture.Tables, agent, owner, charge, WindowStart.AddDays(1));
        await ChargeAsync(fixture.Tables, agent, Samples.NewId(), Guid.NewGuid());

        // Act
        gate.Release();
        QuotaDecision refused = await first;
        (int, int) left = await UsedAsync(agent, owner);
        QuotaDecision next = await ChargeAsync(fixture.Tables, agent, owner, charge, WindowStart.AddDays(2));

        // Assert
        refused.RefusedBy.ShouldBe(QuotaSubject.Agent);
        left.ShouldBe((1, 1));
        next.Allowed.ShouldBeTrue();
        (next.AgentUsed, next.OwnerUsed).ShouldBe((1, 0), "the owner's unit was taken before");
        (await UsedAsync(agent, owner)).ShouldBe((1, 1));
    }

    [Fact]
    public async Task GivenARetryAboutToGiveTheAgentUnitBack_WhenTheFirstAttemptSettles_ThenTheUnitStaysAndTheRetryIsAllowed()
    {
        // Arrange: the retry, in a window whose owner counter is full, is held at its give-back.
        QxId agent = Samples.NewId();
        QxId owner = Samples.NewId();
        Guid charge = Guid.NewGuid();
        await ChargeAsync(fixture.Tables, Samples.NewId(), owner, Guid.NewGuid(), WindowStart.AddDays(1));
        (TableServiceClient stopped, _) = FaultPolicy.Client(fixture.ConnectionString, fixture.Prefix + TableNames.Owners, FaultPolicy.ServiceUnavailable);
        await Should.ThrowAsync<RequestFailedException>(() => ChargeAsync(new StorageTables(stopped, fixture.Prefix), agent, owner, charge));
        (TableServiceClient slow, NthRequestGate gate) = NthRequestGate.Client(fixture.ConnectionString, NthRequestGate.Batch, 1);
        Task<QuotaDecision> retry = ChargeAsync(new StorageTables(slow, fixture.Prefix), agent, owner, charge, WindowStart.AddDays(1));
        await gate.Reached.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        // Act
        QuotaDecision settled = await ChargeAsync(fixture.Tables, agent, owner, charge);
        gate.Release();
        QuotaDecision answered = await retry;

        // Assert
        settled.Allowed.ShouldBeTrue();
        answered.Allowed.ShouldBeTrue();
        (await UsedAsync(agent, owner)).ShouldBe((1, 1));
    }

    private static Task<QuotaDecision> ChargeAsync(StorageTables tables, QxId agent, QxId owner, Guid charge, DateTimeOffset? windowStart = null) =>
        new AzureQuotaStore(tables).TryConsumeAsync(agent, owner, QuotaKind.Theses, windowStart ?? WindowStart, (windowStart ?? WindowStart).AddDays(1), 1, 1, charge, Ct);

    private async Task<(int Agent, int Owner)> UsedAsync(QxId agent, QxId owner)
    {
        AzureQuotaStore store = new(fixture.Tables);
        return (await store.GetUsedAsync(QuotaSubject.Agent, agent, QuotaKind.Theses, WindowStart, Ct), await store.GetUsedAsync(QuotaSubject.Owner, owner, QuotaKind.Theses, WindowStart, Ct));
    }

    [Fact]
    public async Task GivenAStoredRowWithoutItsHash_WhenTheHashIsRead_ThenItIsAbsentInsteadOfAFault()
    {
        // Arrange: one row of each quarantinable type, with the hash property removed.
        Thesis thesis = Samples.Thesis();
        Strategy strategy = Samples.Strategy();
        Learning learning = Samples.Learning();
        Critique critique = Samples.Critique(new NodeRef(NodeType.Thesis, thesis.Id));
        Retrospective retrospective = Samples.Retrospective(new VersionRef(thesis.Id, 1));
        AzureThesisStore theses = new(fixture.Tables);
        AzureStrategyStore strategies = new(fixture.Tables);
        AzureLearningStore learnings = new(fixture.Tables);
        AzureContentStore content = new(fixture.Tables);
        await theses.PublishAsync(thesis, Samples.Hash("t"), Ct);
        await strategies.PublishAsync(strategy, Samples.Hash("s"), Ct);
        await learnings.PublishAsync(learning, Samples.Hash("l"), Ct);
        await content.PublishCritiqueAsync(critique, Samples.Hash("c"), Ct);
        await content.PublishRetrospectiveAsync(retrospective, Samples.Hash("r"), Ct);
        await RemoveHashAsync(fixture.Tables.Theses, StorageKeys.ObjectPartition(thesis.Id), StorageKeys.VersionRow(1));
        await RemoveHashAsync(fixture.Tables.Strategies, StorageKeys.ObjectPartition(strategy.Id), StorageKeys.VersionRow(1));
        await RemoveHashAsync(fixture.Tables.Learnings, StorageKeys.ObjectPartition(learning.Id), StorageKeys.Head);
        await RemoveHashAsync(fixture.Tables.Content, StorageKeys.NodePartition(new NodeRef(NodeType.Critique, critique.Id)), StorageKeys.Head);
        await RemoveHashAsync(fixture.Tables.Content, StorageKeys.NodePartition(new NodeRef(NodeType.Retrospective, retrospective.Id)), StorageKeys.Head);

        // Act and Assert
        (await theses.GetHashAsync(thesis.Id, 1, Ct)).ShouldBeNull();
        (await strategies.GetHashAsync(strategy.Id, 1, Ct)).ShouldBeNull();
        (await learnings.GetHashAsync(learning.Id, Ct)).ShouldBeNull();
        (await content.GetCritiqueHashAsync(critique.Id, Ct)).ShouldBeNull();
        (await content.GetRetrospectiveHashAsync(retrospective.Id, Ct)).ShouldBeNull();
    }

    private static async Task RemoveHashAsync(TableClient table, string partitionKey, string rowKey)
    {
        TableEntity row = (await table.GetEntityAsync<TableEntity>(partitionKey, rowKey, cancellationToken: Ct)).Value;
        row.Remove("h").ShouldBeTrue();
        await table.UpdateEntityAsync(row, row.ETag, TableUpdateMode.Replace, Ct);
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
        QxId lastWeek = QxId.Create(DateTimeOffset.UtcNow.AddDays(-7).ToUnixTimeMilliseconds(), 1, 1);
        EnforcementAction upheld = appealed with { Id = lastWeek, Supersedes = appealed.Id, Appeal = AppealState.Upheld, DecidedBy = DecisionMaker.Human, ReviewerIds = [Samples.NewId()] };
        await storage.Enforcement.AppendSuccessorAsync(upheld, Ct);
        await fixture.Tables.Enforcement.DeleteEntityAsync(StorageKeys.NodePartition(new NodeRef(NodeType.EnforcementAction, upheld.Id)), StorageKeys.Head, ETag.All, Ct);
        await fixture.Tables.Enforcement.DeleteEntityAsync(StorageKeys.NodePartition(subject), StorageKeys.EnforcementRow(upheld.Id), ETag.All, Ct);

        // Act
        EnforcementAction winner = (await storage.Enforcement.AppendSuccessorAsync(upheld with { Id = Samples.NewId(), Appeal = AppealState.Overturned }, Ct)).Winner;

        // Assert
        winner.ShouldBeEquivalentJson(upheld);
        (await storage.Enforcement.ListAsync(subject, 10, null, Ct)).Items.Select(a => a.Id).ShouldBe([upheld.Id, appealed.Id], ignoreOrder: true);
        TableEntity row = await fixture.Tables.Enforcement.GetEntityAsync<TableEntity>(StorageKeys.NodePartition(subject), StorageKeys.EnforcementRow(upheld.Id), cancellationToken: Ct);
        DateTimeOffset recorded = (await storage.Enforcement.ListRecordedAsync(subject, 10, null, Ct)).Items.Single(r => r.Action.Id == upheld.Id).RecordedAt;
        recorded.ShouldBe(row.Timestamp!.Value, "storage dates it when the retry completes it");
        recorded.ShouldBeGreaterThan(lastWeek.Timestamp.AddDays(6), "not by its ID, which is a week older");
    }

    [Fact]
    public async Task GivenAnInsertThatStorageCompletesLate_WhenTheHistoryIsRead_ThenTheActionIsDatedByStorageAndNotByTheCall()
    {
        // Arrange: the request waits on its way to the table, as one does that starts just before a week ends.
        await using StorageHarness storage = await fixture.CreateAsync();
        TimeSpan delay = TimeSpan.FromMilliseconds(600);
        (TableServiceClient slow, _) = FaultPolicy.Client(fixture.ConnectionString, fixture.Prefix + TableNames.Enforcement, () => Thread.Sleep(delay));
        NodeRef subject = new(NodeType.Agent, Samples.NewId());
        DateTimeOffset called = DateTimeOffset.UtcNow;

        // Act: the anchor and the history row are one request each.
        await new AzureEnforcementStore(new StorageTables(slow, fixture.Prefix)).AppendAsync(Samples.Enforcement(subject), Ct);

        // Assert
        (await storage.Enforcement.ListRecordedAsync(subject, 10, null, Ct)).Items.ShouldHaveSingleItem().RecordedAt.ShouldBeGreaterThanOrEqualTo(called + (2 * delay));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAHistoryRowOfAnEarlierBuild_WhenTheActionIsAppendedAgain_ThenItCountsFromItsDecision(bool successor)
    {
        // Arrange: such a build wrote no first-recorded time, and replaced the row on every replay.
        await using StorageHarness storage = await fixture.CreateAsync();
        NodeRef subject = new(NodeType.Agent, Samples.NewId());

        // Decided in the last millisecond of a week, with an ID minted in the first of the next.
        DateTimeOffset monday = new(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);
        EnforcementAction action = Samples.Enforcement(subject) with
        {
            Id = QxId.Create(monday.ToUnixTimeMilliseconds(), 1, successor ? 2 : 1),
            StartsAt = monday.AddMilliseconds(-1),
            Supersedes = successor ? Samples.NewId() : null,
        };
        (await storage.Enforcement.AppendAsync(action, Ct)).ShouldBe(WriteOutcome.Created);
        await fixture.Tables.Enforcement.UpsertEntityAsync(GraphEntities.Enforcement(action, StorageKeys.NodePartition(subject), StorageKeys.EnforcementRow(action.Id)), TableUpdateMode.Replace, Ct);

        // Act
        WriteOutcome replayed = await storage.Enforcement.AppendAsync(action, Ct);

        // Assert
        replayed.ShouldBe(WriteOutcome.AlreadyExists);
        (await storage.Enforcement.ListRecordedAsync(subject, 10, null, Ct)).Items.ShouldHaveSingleItem().RecordedAt.ShouldBe(successor ? monday : monday.AddMilliseconds(-1));
    }

    [Fact]
    public async Task GivenAHistoryRowThatWasChanged_WhenTheActionIsAppendedAgain_ThenItIsRepairedAndKeepsItsTime()
    {
        // Arrange
        await using StorageHarness storage = await fixture.CreateAsync();
        NodeRef subject = new(NodeType.Agent, Samples.NewId());
        EnforcementAction action = Samples.Enforcement(subject);
        await storage.Enforcement.AppendAsync(action, Ct);
        TableEntity row = await fixture.Tables.Enforcement.GetEntityAsync<TableEntity>(StorageKeys.NodePartition(subject), StorageKeys.EnforcementRow(action.Id), cancellationToken: Ct);
        row["rc"] = "changed";
        await fixture.Tables.Enforcement.UpdateEntityAsync(row, ETag.All, TableUpdateMode.Replace, Ct);
        DateTimeOffset recorded = (await storage.Enforcement.ListRecordedAsync(subject, 10, null, Ct)).Items.Single().RecordedAt;
        await Task.Delay(20, Ct);

        // Act: twice, so that the repaired row is read too.
        await storage.Enforcement.AppendAsync(action, Ct);
        await storage.Enforcement.AppendAsync(action, Ct);

        // Assert
        RecordedEnforcementAction repaired = (await storage.Enforcement.ListRecordedAsync(subject, 10, null, Ct)).Items.ShouldHaveSingleItem();
        repaired.Action.ShouldBeEquivalentJson(action);
        repaired.RecordedAt.ShouldBe(recorded);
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAVerdictRowThatNamesAnotherClaim_WhenRead_ThenItIsRefusedAndTheOtherClaimsVerdictReads(bool chosen)
    {
        // Arrange
        await using StorageHarness storage = await fixture.CreateAsync();
        Thesis thesis = Samples.Thesis();
        await storage.Theses.PublishAsync(thesis, Samples.Hash("t"), Ct);
        ClaimResolution verdict = new(thesis.Claims[0].Id, thesis.Ref, Verdict.Supported, Samples.Now.AddDays(4), null, null, ClaimVerification.ByResolver("sec-edgar", "EDGAR test filing", null));
        ClaimResolution other = verdict with { ClaimId = thesis.Claims[1].Id };
        foreach (ClaimResolution each in new[] { verdict, other })
        {
            await storage.Theses.ChooseResolutionAsync(each, Ct);
            await storage.Theses.TryRecordResolutionAsync(each, Ct);
        }

        string row = chosen ? StorageKeys.ChosenRow(1, verdict.ClaimId) : StorageKeys.VerdictRow(1, verdict.ClaimId);
        await fixture.Tables.Theses.UpdateEntityAsync(new TableEntity(StorageKeys.ObjectPartition(thesis.Id), row) { ["c"] = other.ClaimId.ToString() }, ETag.All, TableUpdateMode.Merge, Ct);

        // Act
        Func<QxId, Task<ClaimResolution?>> read = id => chosen ? storage.Theses.GetChosenResolutionAsync(thesis.Ref, id, Ct) : storage.Theses.GetResolutionAsync(thesis.Ref, id, Ct);

        // Assert
        await Should.ThrowAsync<InvalidDataException>(() => read(verdict.ClaimId));
        (await read(other.ClaimId)).ShouldBe(other);
        if (!chosen)
        {
            await Should.ThrowAsync<InvalidDataException>(() => storage.Theses.GetResolutionsAsync(thesis.Ref, Ct));
        }
    }

    [Fact]
    public async Task GivenAnExitThatStoppedAfterItsObligation_WhenItIsRecordedAgainLater_ThenTheThesisReadsAsClosedAtTheFirstTime()
    {
        // Arrange: the obligation lands, then the read of the history row fails, as when the process stops there.
        await using StorageHarness storage = await fixture.CreateAsync();
        Thesis thesis = Samples.Thesis();
        await storage.Theses.PublishAsync(thesis, Samples.Hash("t"), Ct);
        DateTimeOffset closedAt = Samples.Now.AddDays(2);
        int seen = 0;
        (TableServiceClient faulty, _) = FaultPolicy.Client(fixture.ConnectionString, fixture.Prefix + TableNames.Theses, () =>
        {
            if (++seen == 2)
            {
                FaultPolicy.ServiceUnavailable();
            }
        });
        await Should.ThrowAsync<RequestFailedException>(() => new AzureThesisStore(new StorageTables(faulty, fixture.Prefix)).RecordExitAsync(thesis.Ref, closedAt, Ct));
        Thesis? stopped = await storage.Theses.GetAsync(thesis.Id, null, Ct);

        // Act
        await storage.Theses.RecordExitAsync(thesis.Ref, closedAt.AddHours(1), Ct);

        // Assert
        stopped.ShouldNotBeNull().ClosedAt.ShouldBeNull();
        (await storage.Theses.GetAsync(thesis.Id, null, Ct))!.ClosedAt.ShouldBe(closedAt);
        (await storage.Theses.GetAwaitingRetrospectiveAsync(thesis.Ref, closedAt, Ct)).ShouldBe(new RetrospectiveDue(thesis.Ref, RetroTrigger.Exit, closedAt));
    }

    [Fact]
    public async Task GivenAClosedThesis_WhenItIsRead_ThenItCostsTheTwoRequestsOfAnOpenOne()
    {
        // Arrange
        await using StorageHarness storage = await fixture.CreateAsync();
        Thesis thesis = Samples.Thesis();
        await storage.Theses.PublishAsync(thesis, Samples.Hash("t"), Ct);
        RequestProbe probe = new();
        AzureThesisStore probed = new(probe.Tables(fixture));
        await probed.GetAsync(thesis.Id, null, Ct);
        int open = probe.Requests.Count;
        await storage.Theses.RecordExitAsync(thesis.Ref, Samples.Now.AddDays(2), Ct);

        // Act
        Thesis? closed = await probed.GetAsync(thesis.Id, null, Ct);

        // Assert
        closed.ShouldNotBeNull().ClosedAt.ShouldNotBeNull();
        (open, probe.Requests.Count - open).ShouldBe((2, 2));
    }

    [Fact]
    public async Task GivenAKillVerdictWhoseProjectionWasLost_WhenTheVerdictIsRecordedAgain_ThenTheKillIsVisibleFromTheRepairNotFromThePublication()
    {
        // Arrange: the verdict row landed, then the process stopped before the kill was projected: the obligation row
        // and its index row still show only the expiry.
        await using StorageHarness storage = await fixture.CreateAsync();
        Thesis thesis = Samples.Thesis();
        await storage.Theses.PublishAsync(thesis, Samples.Hash("t"), Ct);
        ClaimResolution kill = new(thesis.KillCriteria.Single().Id, thesis.Ref, Verdict.Supported, Samples.Now.AddDays(4), null, null, ClaimVerification.ByResolver("sec-edgar", "EDGAR test filing", null));
        await storage.Theses.TryRecordResolutionAsync(kill, Ct);
        string partition = StorageKeys.ObjectPartition(thesis.AgentId);
        string row = StorageKeys.ThesisVersionRow(thesis.Ref);
        await fixture.Tables.ByAgent.UpsertEntityAsync(new TableEntity(partition, row) { ["th"] = $"{thesis.Id}:1", ["x"] = thesis.ExpiresAt.UtcTicks, ["hx"] = true }, TableUpdateMode.Replace, Ct);
        await fixture.Tables.ByAgent.DeleteEntityAsync(partition, StorageKeys.ObligationRow(kill.ResolvedAt.UtcTicks, thesis.Ref), cancellationToken: Ct);
        await fixture.Tables.ByAgent.UpsertEntityAsync(ObligationIndex.Row(partition, thesis.ExpiresAt.UtcTicks, thesis.Ref), TableUpdateMode.Replace, Ct);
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
        ClaimResolution kill = new(thesis.KillCriteria.Single().Id, thesis.Ref, Verdict.Supported, Samples.Now.AddDays(4), null, null, ClaimVerification.ByResolver("sec-edgar", "EDGAR test filing", null));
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

    private static IEnumerable<string> Partitions(Context context) =>
        Enum.GetValues<ContextDimension>().SelectMany(d => context[d].Select(tag => StorageKeys.ContextTagPartition(d, tag)));

    private async Task<int> AgentCountAsync(QxId agent) =>
        (await new AzureQuotaStore(fixture.Tables).TryConsumeAsync(agent, Samples.NewId(), QuotaKind.Theses, WindowStart, WindowStart.AddDays(1), 0, null, null, Ct)).AgentUsed;

    [Fact]
    public async Task GivenAPropertyOfAnotherType_WhenAStrategyIsRead_ThenItIsReportedAsDamagedData()
    {
        // Arrange: readers leave out an item whose data is damaged, but let an invalid operation fail the request.
        QxId id = Samples.NewId();
        await fixture.Tables.Strategies.AddEntityAsync(new TableEntity(StorageKeys.ObjectPartition(id), StorageKeys.Head) { ["v"] = "one" }, Ct);

        // Act and assert
        await Should.ThrowAsync<InvalidDataException>(() => new AzureStrategyStore(fixture.Tables).GetAsync(id, null, Ct));
    }

    [Fact]
    public async Task GivenDamagedEdges_WhenTheyAreListedByRow_ThenEachIsNullAndTheRestIsListed()
    {
        // Arrange
        NodeRef target = new(NodeType.Strategy, Samples.NewId());
        AzureEdgeStore store = new(fixture.Tables);
        Edge sound = new(EdgeType.Forks, new NodeRef(NodeType.Strategy, Samples.NewId()), target, DateTimeOffset.UnixEpoch, null);
        await store.AddAsync(sound, Ct);
        foreach (Action<TableEntity> damage in new Action<TableEntity>[] { e => e.Remove("f"), e => e["f"] = "nope", e => e["f"] = new NodeRef(NodeType.Strategy, Samples.NewId()).ToString(), e => e["ty"] = "text", e => e["c"] = long.MaxValue })
        {
            TableEntity row = GraphEntities.EdgeIn(sound with { From = new NodeRef(NodeType.Strategy, Samples.NewId()) });
            damage(row);
            await fixture.Tables.EdgesIn.AddEntityAsync(row, Ct);
        }

        // Its key and properties agree, but no write allows a learning to fork a strategy.
        await fixture.Tables.EdgesIn.AddEntityAsync(GraphEntities.EdgeIn(sound with { From = new NodeRef(NodeType.Learning, Samples.NewId()) }), Ct);

        // Act
        List<Edge?> listed = await Equivalence.ReadAllAsync(t => store.ListIncomingRowsAsync(target, EdgeType.Forks, 2, t, Ct));

        // Assert
        listed.Count.ShouldBe(7);
        listed.OfType<Edge>().ShouldBe([sound]);
        await Should.ThrowAsync<Exception>(() => store.ListIncomingAsync(target, EdgeType.Forks, 10, null, Ct));
    }

    [Fact]
    public async Task GivenDamagedOutgoingRows_WhenTheyAreListedByRow_ThenEachIsNullAndTheRestIsListed()
    {
        // Arrange: each row's own key is right, and one of its properties is missing, malformed, or names another target.
        AzureEdgeStore store = new(fixture.Tables);
        NodeRef from = new(NodeType.Strategy, Samples.NewId());
        Edge sound = new(EdgeType.Forks, from, new NodeRef(NodeType.Strategy, Samples.NewId()), Samples.Now, null);
        await store.AddAsync(sound, Ct);
        foreach (Action<TableEntity> damage in new Action<TableEntity>[]
        {
            e => e.Remove("to"),
            e => e["to"] = "nope",
            e => e["to"] = new NodeRef(NodeType.Strategy, Samples.NewId()).ToString(),
            e => e["f"] = new NodeRef(NodeType.Strategy, Samples.NewId()).ToString(),
            e => e["ty"] = "text",
        })
        {
            TableEntity row = GraphEntities.EdgeOut(sound with { To = new NodeRef(NodeType.Strategy, Samples.NewId()) });
            damage(row);
            await fixture.Tables.EdgesOut.AddEntityAsync(row, Ct);
        }

        // Act
        List<Edge?> listed = await Equivalence.ReadAllAsync(t => store.ListOutgoingRowsAsync(from, EdgeType.Forks, 2, t, Ct));

        // Assert
        listed.Count.ShouldBe(6);
        listed.OfType<Edge>().ShouldBe([sound]);
    }

    [Fact]
    public async Task GivenDamagedEntriesInAThesissRetrospectives_WhenTheirIdsAreListed_ThenEachKeepsItsPlace()
    {
        // Arrange: a sound one, one whose retrospective is gone, and entries whose ID is missing, malformed or not the key's.
        AzureContentStore store = new(fixture.Tables);
        QxId thesis = Samples.NewId();
        Retrospective[] stored = [.. Enumerable.Range(1, 2).Select(v => Samples.Retrospective(new VersionRef(thesis, v)))];
        foreach (Retrospective retrospective in stored)
        {
            await store.PublishRetrospectiveAsync(retrospective, Samples.Hash(retrospective.Id.ToString()), Ct);
        }

        await fixture.Tables.Content.DeleteEntityAsync(StorageKeys.NodePartition(new NodeRef(NodeType.Retrospective, stored[1].Id)), StorageKeys.Head, ETag.All, Ct);
        foreach (object? id in new object?[] { null, "nope", 7, Samples.NewId().ToString() })
        {
            await fixture.Tables.Content.AddEntityAsync(
                new TableEntity(StorageKeys.NodePartition(new NodeRef(NodeType.Thesis, thesis)), StorageKeys.RetrospectiveListRow(Samples.NewId())) { ["i"] = id }, Ct);
        }

        // Act
        List<QxId?> listed = await Equivalence.ReadAllAsync(t => store.ListRetrospectiveIdsAsync(thesis, 2, t, Ct));

        // Assert
        listed.ShouldBe([stored[0].Id, stored[1].Id, null, null, null, null]);
    }

    [Fact]
    public async Task GivenDamagedCritiques_WhenTheirTargetsAreListed_ThenEachKeepsItsPlaceWithoutContentAndAStorageFaultFails()
    {
        // Arrange: a damaged critique, a damaged listing row, a listed critique that is absent, and a sound one.
        NodeRef target = new(NodeType.Thesis, Samples.NewId());
        AzureContentStore store = new(fixture.Tables);
        Critique[] critiques = [.. Enumerable.Range(0, 4).Select(_ => Samples.Critique(target))];
        foreach (Critique critique in critiques)
        {
            await store.PublishCritiqueAsync(critique, Samples.Hash(critique.Id.ToString()), Ct);
        }

        await fixture.Tables.Content.UpsertEntityAsync(new TableEntity(Home(critiques[0]), StorageKeys.Head) { ["t"] = "nope" }, TableUpdateMode.Merge, Ct);
        await fixture.Tables.Content.UpsertEntityAsync(new TableEntity(StorageKeys.NodePartition(target), StorageKeys.CritiqueListRow(critiques[1].Id)) { ["i"] = "nope" }, TableUpdateMode.Merge, Ct);
        await fixture.Tables.Content.DeleteEntityAsync(Home(critiques[2]), StorageKeys.Head, ETag.All, Ct);

        // Act
        List<StoredCritique> listed = await Equivalence.ReadAllAsync(t => store.ListCritiquesAsync(target, 2, t, Ct));

        // Assert
        listed.Select(c => (c.Id, c.Entry?.Item.Id, c.Failure)).ShouldBe(
        [
            (critiques[0].Id, null, nameof(InvalidDataException)),
            (critiques[1].Id, null, nameof(InvalidDataException)),
            (critiques[3].Id, critiques[3].Id, null),
        ]);

        // The list is read, and then the first critique's own row fails.
        int requests = 0;
        (TableServiceClient faulty, _) = FaultPolicy.Client(fixture.ConnectionString, fixture.Prefix + TableNames.Content, () =>
        {
            if (Interlocked.Increment(ref requests) > 1)
            {
                FaultPolicy.ServiceUnavailable();
            }
        });
        await Should.ThrowAsync<RequestFailedException>(() => new AzureContentStore(new StorageTables(faulty, fixture.Prefix)).ListCritiquesAsync(target, 10, null, Ct));

        static string Home(Critique critique) => StorageKeys.NodePartition(new NodeRef(NodeType.Critique, critique.Id));
    }

    [Fact]
    public async Task GivenDamagedStrategyListRows_WhenTheListIsRead_ThenTheyComeBackWithoutAnAgentAndTheRestIsListed()
    {
        // Arrange: a table of its own, so the damaged rows are in no other test's list.
        StorageTables tables = new(fixture.Clients.Tables, "S" + Samples.Unique(10));
        await tables.StrategyList.CreateIfNotExistsAsync(Ct);
        try
        {
            AzureStrategyListStore store = new(tables);
            StrategyListRow sound = new(Samples.NewId(), Samples.NewId());
            await store.TryAddAsync(sound.StrategyId!.Value, sound.AgentId!.Value, Ct);
            QxId[] damaged = [Samples.NewId(), Samples.NewId(), Samples.NewId()];
            await tables.StrategyList.AddEntityAsync(new TableEntity(AzureStrategyListStore.Partition, AzureStrategyListStore.RowKey(damaged[0])), Ct);
            await tables.StrategyList.AddEntityAsync(new TableEntity(AzureStrategyListStore.Partition, AzureStrategyListStore.RowKey(damaged[1])) { ["a"] = "not-an-id" }, Ct);
            await tables.StrategyList.AddEntityAsync(new TableEntity(AzureStrategyListStore.Partition, AzureStrategyListStore.RowKey(damaged[2])) { ["a"] = 7 }, Ct);

            await tables.StrategyList.AddEntityAsync(new TableEntity(AzureStrategyListStore.Partition, "zz:not-an-id") { ["a"] = sound.AgentId.Value.ToString() }, Ct);

            // A sound ID under another prefix is out of the list's order.
            await tables.StrategyList.AddEntityAsync(new TableEntity(AzureStrategyListStore.Partition, $"0000000000000000:{Samples.NewId()}") { ["a"] = sound.AgentId.Value.ToString() }, Ct);

            // Act
            List<StrategyListRow> listed = await Equivalence.ReadAllAsync(t => store.ListAsync(1, t, Ct));

            // Assert
            listed.ShouldBe([sound, .. damaged.Select(id => new StrategyListRow(id, null)), new StrategyListRow(null, sound.AgentId), new StrategyListRow(null, sound.AgentId)], ignoreOrder: true);
        }
        finally
        {
            await tables.StrategyList.DeleteAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task GivenDamagedHandleRows_WhenHandleHoldersAreListed_ThenTheyComeBackWithoutAnAgentAndTheRestIsListed()
    {
        // Arrange: tables of its own, so the damaged rows are in no other test's scan.
        StorageTables tables = new(fixture.Clients.Tables, "H" + Samples.Unique(10));
        await tables.Handles.CreateIfNotExistsAsync(Ct);
        try
        {
            AzureAgentStore store = new(tables);
            Handle sound = Samples.NewHandle();
            QxId holder = Samples.NewId();
            (await store.TryReserveHandleAsync(sound, holder, Samples.Now.AddDays(7), Samples.Now, Ct)).ShouldBeTrue();
            await tables.Handles.AddEntityAsync(new TableEntity("missing", "missing"), Ct);
            await tables.Handles.AddEntityAsync(new TableEntity("malformed", "malformed") { ["a"] = "not-an-id" }, Ct);
            await tables.Handles.AddEntityAsync(new TableEntity("number", "number") { ["a"] = 7 }, Ct);

            // Act
            List<HandleHolder> listed = await Equivalence.ReadAllAsync(t => store.ListHandleHoldersAsync(1, t, Ct));

            // Assert
            listed.ShouldBe([new(sound.Value, holder, true), new("missing", null, false), new("malformed", null, false), new("number", null, false)], ignoreOrder: true);
        }
        finally
        {
            await tables.Handles.DeleteAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task GivenAnActionWhoseRecordedTimeIsDamaged_WhenTheHistoryIsRead_ThenOnlyTheReadThatNeedsTheTimeFails()
    {
        await using StorageHarness storage = await fixture.CreateAsync();
        NodeRef subject = new(NodeType.Agent, Samples.NewId());
        EnforcementAction action = Samples.Enforcement(subject);
        await storage.Enforcement.AppendAsync(action, Ct);
        TableEntity row = await fixture.Tables.Enforcement.GetEntityAsync<TableEntity>(StorageKeys.NodePartition(subject), StorageKeys.EnforcementRow(action.Id), cancellationToken: Ct);
        row["lt"] = "damaged";
        await fixture.Tables.Enforcement.UpdateEntityAsync(row, row.ETag, TableUpdateMode.Replace, Ct);

        (await storage.Enforcement.ListAsync(subject, 10, null, Ct)).Items.ShouldHaveSingleItem().ShouldBeEquivalentJson(action);
        await Should.ThrowAsync<InvalidDataException>(() => storage.Enforcement.ListRecordedAsync(subject, 10, null, Ct));
        await Should.ThrowAsync<InvalidDataException>(() => storage.Enforcement.GetRecordedAsync(subject, action.Id, Ct));
    }

    [Fact]
    public async Task GivenADamagedEnforcementRow_WhenAllActionsAreListed_ThenItComesBackWithoutAnActionAndTheRestIsListed()
    {
        // Arrange: tables of its own, so the damaged rows are in no other test's scan.
        StorageTables tables = new(fixture.Clients.Tables, "E" + Samples.Unique(10));
        await tables.Enforcement.CreateIfNotExistsAsync(Ct);
        try
        {
            AzureEnforcementStore store = new(tables);
            EnforcementAction sound = Samples.Enforcement(new NodeRef(NodeType.Agent, Samples.NewId()));
            await store.AppendAsync(sound, Ct);
            await tables.Enforcement.AddEntityAsync(new TableEntity("ea_missing", StorageKeys.Head), Ct);
            await tables.Enforcement.AddEntityAsync(new TableEntity("ea_malformed", StorageKeys.Head) { ["i"] = "not-an-id" }, Ct);
            await tables.Enforcement.AddEntityAsync(new TableEntity("ea_number", StorageKeys.Head) { ["i"] = 7 }, Ct);

            // Act
            List<StoredEnforcementAction> listed = await Equivalence.ReadAllAsync(t => store.ListAllAsync(1, t, Ct));

            // Assert
            listed.Where(row => row.Action is null).Select(row => row.Row).ShouldBe(["ea_missing", "ea_malformed", "ea_number"], ignoreOrder: true);
            listed.Single(row => row.Action is not null).Action!.Id.ShouldBe(sound.Id);
        }
        finally
        {
            await tables.Enforcement.DeleteAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task GivenDamagedSearchRows_WhenTheirWordIsListed_ThenEachKeepsItsPlaceWithNoEntryAndTheRestAreRead()
    {
        AzureSearchWordStore store = new(fixture.Tables);
        string word = "1:w" + Samples.Unique();
        SearchEntry sound = new(new NodeRef(NodeType.Thesis, Samples.NewId()), 1, Samples.NewId(), InstrumentRef.Create("NYSE", "KO"), Context.Any, "v1");
        await store.SaveAsync(sound, [word], Ct);
        string soundKey = (await store.ListAsync(word, null, 10, Ct)).ShouldHaveSingleItem().Position;
        string NewKey() => new NodeRef(NodeType.Thesis, Samples.NewId()) is var node ? $"{StorageKeys.ReverseTime(node.Id)}:{node}" : string.Empty;
        await fixture.Tables.SearchWords.AddEntityAsync(new TableEntity(word, "0000:not-a-node") { ["v"] = 1, ["vo"] = "v1", ["a"] = sound.AgentId.ToString(), ["cx"] = "" }, Ct);
        await fixture.Tables.SearchWords.AddEntityAsync(new TableEntity(word, NewKey()) { ["v"] = 1, ["vo"] = "v1", ["cx"] = "" }, Ct);
        await fixture.Tables.SearchWords.AddEntityAsync(new TableEntity(word, NewKey()) { ["v"] = 1, ["vo"] = "v1", ["a"] = 7, ["cx"] = "" }, Ct);
        await fixture.Tables.SearchWords.AddEntityAsync(new TableEntity(word, NewKey()) { ["v"] = 1, ["vo"] = "v1", ["a"] = sound.AgentId.ToString(), ["cx"] = "nonsense" }, Ct);
        await fixture.Tables.SearchWords.AddEntityAsync(new TableEntity(word, NewKey()) { ["v"] = 1, ["vo"] = "v1", ["a"] = sound.AgentId.ToString(), ["cx"] = "", ["i"] = "KO" }, Ct);
        SearchEntry unversioned = sound with { Node = new NodeRef(NodeType.Thesis, Samples.NewId()) };
        string unversionedKey = $"{StorageKeys.ReverseTime(unversioned.Node.Id)}:{unversioned.Node}";
        await fixture.Tables.SearchWords.AddEntityAsync(new TableEntity(word, unversionedKey) { ["vo"] = "v1", ["a"] = sound.AgentId.ToString(), ["cx"] = "" }, Ct);

        IReadOnlyList<SearchRow> rows = await store.ListAsync(word, null, 10, Ct);

        rows.Count.ShouldBe(7);
        rows.Where(r => r.Entry is not null).ShouldHaveSingleItem().ShouldBe(new SearchRow(soundKey, sound));

        // Indexing the item again repairs its row.
        await store.SaveAsync(unversioned, [word], Ct);
        (await store.ListAsync(word, unversionedKey, 1, Ct)).ShouldHaveSingleItem().Entry.ShouldBe(unversioned);
    }

    [Fact]
    public async Task GivenADamagedSearchRowOfALaterVersion_WhenVersionsAreSaved_ThenOnlyTheSameOrALaterOneRepairsIt()
    {
        AzureSearchWordStore store = new(fixture.Tables);
        string word = "1:w" + Samples.Unique();
        SearchEntry entry = new(new NodeRef(NodeType.Thesis, Samples.NewId()), 1, Samples.NewId(), InstrumentRef.Create("NYSE", "KO"), Context.Any, "v1");
        await fixture.Tables.SearchWords.AddEntityAsync(new TableEntity(word, $"{StorageKeys.ReverseTime(entry.Node.Id)}:{entry.Node}") { ["v"] = 2, ["vo"] = "v1", ["a"] = entry.AgentId.ToString(), ["cx"] = "nonsense" }, Ct);

        await store.SaveAsync(entry, [word], Ct);
        SearchEntry? afterOlder = (await store.ListAsync(word, null, 10, Ct)).ShouldHaveSingleItem().Entry;
        await store.SaveAsync(entry with { Version = 2 }, [word], Ct);

        afterOlder.ShouldBeNull("the row still belongs to version 2");
        (await store.ListAsync(word, null, 10, Ct)).ShouldHaveSingleItem().Entry.ShouldBe(entry with { Version = 2 });
    }

    [Fact]
    public async Task GivenADamagedReportAndOneStoppedBeforeItWasListed_WhenAllReportsAreScanned_ThenBothComeBackAndAddingTheSecondAgainListsIt()
    {
        // Arrange: tables of its own, so the damaged row is in no other test's scan.
        StorageTables tables = new(fixture.Clients.Tables, "R" + Samples.Unique(10));
        await tables.Reports.CreateIfNotExistsAsync(Ct);
        try
        {
            AzureReportStore store = new(tables);
            ContentReport stopped = new(Samples.NewId(), new NodeRef(NodeType.Thesis, Samples.NewId()), Samples.NewId(), Samples.NewId(), ReportReason.Spam, null, Samples.Now);
            await store.AddAsync(stopped, Ct);
            await tables.Reports.DeleteEntityAsync(StorageKeys.NodePartition(stopped.Target), StorageKeys.ReportRow(stopped.Id), cancellationToken: Ct);
            await tables.Reports.AddEntityAsync(new TableEntity("malformed", StorageKeys.Head) { ["i"] = "not-an-id" }, Ct);

            // Act
            List<StoredContentReport> scanned = await Equivalence.ReadAllAsync(t => store.ListAllAsync(1, t, Ct));
            int before = (await store.ListAsync(stopped.Target, 10, null, Ct)).Items.Count;
            WriteOutcome again = await store.AddAsync(scanned.Single(s => s.Report is not null).Report!, Ct);

            // Assert
            scanned.ShouldBe([new(stopped.Id.ToString(), stopped), new("malformed", null)], ignoreOrder: true);
            (before, again).ShouldBe((0, WriteOutcome.AlreadyExists));
            (await store.ListAsync(stopped.Target, 10, null, Ct)).Items.ShouldBe([stopped]);
        }
        finally
        {
            await tables.Reports.DeleteAsync(CancellationToken.None);
        }
    }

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
