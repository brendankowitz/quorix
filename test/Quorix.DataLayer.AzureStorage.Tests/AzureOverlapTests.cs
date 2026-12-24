// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Diagnostics.Metrics;
using System.Text.Json.Nodes;
using Azure.Data.Tables;
using Azure.Storage.Blobs;
using Azure.Storage.Queues;
using Microsoft.Extensions.Time.Testing;
using Quorix.DataLayer.AzureStorage.Queues;
using Quorix.DataLayer.AzureStorage.Stores;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.DataLayer.AzureStorage.TransparencyLog;
using Quorix.DataLayer.Testing;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Tests;

/// <summary>Overlapping writers, reader pruning, undecodable messages and log restarts after a size roll.</summary>
public sealed class AzureOverlapTests(AzuriteFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenASaveWhoseProjectionRunsAfterALaterSave_WhenBothFinish_ThenOnlyTheCurrentPointerRemains()
    {
        // Arrange: state 0 has key K0. Save A (key K1) commits, then its pointer writes are held. Save B
        // moves back to K0 and finishes. A's held writes then upsert an orphan K1 and delete B's live K0.
        await using StorageHarness storage = await fixture.CreateAsync();
        Context context = Samples.ContextWith(Samples.NewTag());
        Learning learning = Samples.Learning(context);
        await storage.Learnings.PublishAsync(learning, Samples.Hash("l"), Ct);
        LearningContextState initial = Samples.State(learning.Id, context, LearningStatus.Hypothesis, 2);
        LearningContextState stateA = Samples.State(learning.Id, context, LearningStatus.Adopted, 9);
        LearningContextState stateB = initial with { Reason = "Moved back." };
        await storage.Learnings.SaveStateAsync(initial, null, Ct);

        (TableServiceClient gated, GatePolicy gate) = GatePolicy.Client(fixture.ConnectionString, fixture.Prefix + TableNames.ByContext);
        AzureLearningStore storeA = new(new StorageTables(gated, fixture.Prefix));
        VersionToken token0 = (await storage.Learnings.GetStateAsync(learning.Id, context.Hash, Ct))!.Version;

        // Act
        Task<ConditionalWriteResult> saveA = storeA.SaveStateAsync(stateA, token0, Ct);
        await gate.Reached.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        VersionToken tokenA = (await storage.Learnings.GetStateAsync(learning.Id, context.Hash, Ct))!.Version;
        ConditionalWriteResult savedB = await storage.Learnings.SaveStateAsync(stateB, tokenA, Ct);
        gate.Release();
        await saveA;

        // Assert
        savedB.Status.ShouldBe(ConditionalWriteStatus.Updated);
        string liveKey = StorageKeys.LearningByContextRow(stateB);
        liveKey.ShouldBe(StorageKeys.LearningByContextRow(initial));
        foreach (string partition in Partitions(context))
        {
            (await PointerKeysAsync(partition, learning.Id)).ShouldBe([liveKey]);
        }

        Page<LearningContextState> listed = await storage.Learnings.ListByContextAsync(ContextDimension.Sector, context[ContextDimension.Sector][0], null, 50, null, Ct);
        listed.Items.Where(s => s.LearningId == learning.Id).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task GivenAStalePointer_WhenListing_ThenItIsSkippedAndDeleted()
    {
        await using StorageHarness storage = await fixture.CreateAsync();
        Context context = Samples.ContextWith(Samples.NewTag());
        Learning learning = Samples.Learning(context);
        await storage.Learnings.PublishAsync(learning, Samples.Hash("l"), Ct);
        LearningContextState state = Samples.State(learning.Id, context, LearningStatus.Contested, 4);
        await storage.Learnings.SaveStateAsync(state, null, Ct);
        string tag = context[ContextDimension.Sector][0];
        string partition = StorageKeys.ContextTagPartition(ContextDimension.Sector, tag);
        string staleKey = StorageKeys.LearningByContextRow(state with { SupportingCount = 1 });
        await fixture.Tables.ByContext.AddEntityAsync(new TableEntity(partition, staleKey) { ["i"] = learning.Id.ToString(), ["ch"] = context.Hash }, Ct);

        Page<LearningContextState> listed = await storage.Learnings.ListByContextAsync(ContextDimension.Sector, tag, null, 50, null, Ct);

        listed.Items.Where(s => s.LearningId == learning.Id).ShouldHaveSingleItem();
        (await PointerKeysAsync(partition, learning.Id)).ShouldBe([StorageKeys.LearningByContextRow(state)]);
    }

    [Theory]
    [InlineData("n", null)]
    [InlineData("a", long.MaxValue)]
    [InlineData("a", -1L)]
    public void GivenAMessageWithAnInvalidField_WhenDecoding_ThenItIsReportedAsUndecodable(string field, long? value)
    {
        AcceptedWriteCodec codec = new();
        JsonObject json = JsonNode.Parse(codec.Encode(new AcceptedWrite(new NodeRef(NodeType.Thesis, Samples.NewId()), 1, Samples.Hash("x"), Samples.Now)))!.AsObject();
        json[field] = value is null ? null : JsonValue.Create(value.Value);

        Should.Throw<InvalidDataException>(() => codec.Decode(json.ToJsonString()));
    }

    [Theory]
    [InlineData("i", "not-an-id")]
    [InlineData("r", "")]
    [InlineData("rv", "")]
    [InlineData("rv", " ")]
    [InlineData("rv", null)]
    public void GivenAQuarantineWithAnInvalidField_WhenDecoding_ThenItIsReportedAsUndecodable(string field, string? value)
    {
        AcceptedWriteCodec codec = new();
        AcceptedWrite write = new(new NodeRef(NodeType.Thesis, Samples.NewId()), 1, Samples.Hash("x"), Samples.Now)
        {
            Quarantine = new AcceptedQuarantine(Samples.NewId(), "injection_payload", "2026-06"),
        };
        JsonObject json = JsonNode.Parse(codec.Encode(write))!.AsObject();
        codec.Decode(json.ToJsonString()).ShouldBe(write);
        json["q"]![field] = value is null ? null : JsonValue.Create(value);

        Should.Throw<InvalidDataException>(() => codec.Decode(json.ToJsonString()));
    }

    [Theory]
    [InlineData("e", -3)]
    [InlineData("e", 4)]
    [InlineData("e", int.MaxValue)]
    [InlineData("e", "1")]
    [InlineData("e", null)]
    [InlineData("g", "not-an-id")]
    [InlineData("g", null)]
    public void GivenAnAttestationWithAnInvalidField_WhenDecoding_ThenItIsReportedAsUndecodable(string field, object? value)
    {
        AcceptedWriteCodec codec = new();
        AcceptedWrite write = new(new NodeRef(NodeType.Claim, Samples.NewId()), null, Samples.Hash("x"), Samples.Now) { Attestation = new AcceptedAttestation(Samples.NewId(), 3) };
        JsonObject json = JsonNode.Parse(codec.Encode(write))!.AsObject();
        codec.Decode(json.ToJsonString()).ShouldBe(write);
        json["t"]![field] = value switch { int number => JsonValue.Create(number), string text => JsonValue.Create(text), _ => null };

        Should.Throw<InvalidDataException>(() => codec.Decode(json.ToJsonString()));
    }

    [Fact]
    public void GivenAQuarantineWithoutAnAgent_WhenDecoding_ThenTheAgentIsAbsent()
    {
        AcceptedWriteCodec codec = new();
        AcceptedWrite write = new(new NodeRef(NodeType.Thesis, Samples.NewId()), 1, Samples.Hash("x"), Samples.Now)
        {
            Quarantine = new AcceptedQuarantine(Samples.NewId(), "injection_payload", "2026-06"),
        };

        codec.Decode(codec.Encode(write)).Quarantine!.AgentId.ShouldBeNull();
        codec.Decode(codec.Encode(write)).Quarantine!.SubjectVersion.ShouldBeNull();
        codec.Decode(codec.Encode(write)).Quarantine!.SubjectHash.ShouldBeNull();
    }

    [Fact]
    public void GivenAQuarantineWithASubjectHash_WhenDecoding_ThenTheHashRoundTrips()
    {
        AcceptedWriteCodec codec = new();
        AcceptedWrite write = new(new NodeRef(NodeType.Thesis, Samples.NewId()), 2, Samples.Hash("x"), Samples.Now)
        {
            Quarantine = new AcceptedQuarantine(Samples.NewId(), "injection_payload", "2026-06") { SubjectVersion = 2, SubjectHash = Samples.Hash("held") },
        };

        codec.Decode(codec.Encode(write)).ShouldBe(write);
    }

    [Fact]
    public void GivenAQuarantineWithAMalformedSubjectHash_WhenDecoding_ThenItIsReportedAsUndecodable()
    {
        AcceptedWriteCodec codec = new();
        AcceptedWrite write = new(new NodeRef(NodeType.Thesis, Samples.NewId()), 1, Samples.Hash("x"), Samples.Now)
        {
            Quarantine = new AcceptedQuarantine(Samples.NewId(), "injection_payload", "2026-06") { SubjectHash = Samples.Hash("held") },
        };
        JsonObject json = JsonNode.Parse(codec.Encode(write))!.AsObject();
        json["q"]!["sh"] = "not-a-hash";

        Should.Throw<InvalidDataException>(() => codec.Decode(json.ToJsonString()));
    }

    [Fact]
    public void GivenAQuarantineWithASubjectVersion_WhenDecoding_ThenTheVersionRoundTrips()
    {
        AcceptedWriteCodec codec = new();
        AcceptedWrite write = new(new NodeRef(NodeType.Thesis, Samples.NewId()), 2, Samples.Hash("x"), Samples.Now)
        {
            Quarantine = new AcceptedQuarantine(Samples.NewId(), "injection_payload", "2026-06") { SubjectVersion = 2 },
        };

        codec.Decode(codec.Encode(write)).ShouldBe(write);
    }

    [Fact]
    public void GivenAQuarantineWithAnAgent_WhenDecoding_ThenTheAgentRoundTrips()
    {
        AcceptedWriteCodec codec = new();
        QxId agentId = Samples.NewId();
        AcceptedWrite write = new(new NodeRef(NodeType.Thesis, Samples.NewId()), 1, Samples.Hash("x"), Samples.Now)
        {
            Quarantine = new AcceptedQuarantine(Samples.NewId(), "injection_payload", "2026-06") { AgentId = agentId },
        };

        codec.Decode(codec.Encode(write)).ShouldBe(write);
    }

    [Fact]
    public void GivenAQuarantineWithAMalformedAgent_WhenDecoding_ThenItIsReportedAsUndecodable()
    {
        AcceptedWriteCodec codec = new();
        AcceptedWrite write = new(new NodeRef(NodeType.Thesis, Samples.NewId()), 1, Samples.Hash("x"), Samples.Now)
        {
            Quarantine = new AcceptedQuarantine(Samples.NewId(), "injection_payload", "2026-06") { AgentId = Samples.NewId() },
        };
        JsonObject json = JsonNode.Parse(codec.Encode(write))!.AsObject();
        json["q"]!["ag"] = "not-an-id";

        Should.Throw<InvalidDataException>(() => codec.Decode(json.ToJsonString()));
    }

    [Fact]
    public async Task GivenASizeRolledSegmentWithRoomLeft_WhenAWriterRestarts_ThenItContinuesInTheHighestSegment()
    {
        // Arrange: segments hold 100 bytes (3 leaves). Two single leaves fill 64 bytes; a group of two
        // (64 bytes) no longer fits, so it rolls to segment 1, leaving room for one leaf in segment 0.
        AzureTransparencyLogOptions options = new() { MaxSegmentBytes = 100 };
        BlobContainerClient container = fixture.Clients.Blobs.GetBlobContainerClient(fixture.Prefix.ToLowerInvariant() + "log" + Samples.Unique(10));
        await container.CreateIfNotExistsAsync(cancellationToken: Ct);
        try
        {
            FakeTimeProvider clock = new(Samples.Now);
            long hour = Samples.Now.ToUnixTimeSeconds() / 3600;
            NodeRef node = new(NodeType.Thesis, Samples.NewId());
            AzureTransparencyLog writer = new(container, fixture.Tables, clock, options);
            List<long> indexes = [];
            indexes.Add((await writer.AppendAsync(node, 1, Samples.Hash(Samples.Unique()), Samples.Now, Ct)).Index);
            indexes.Add((await writer.AppendAsync(node, 2, Samples.Hash(Samples.Unique()), Samples.Now, Ct)).Index);
            indexes.AddRange((await writer.AppendAsync([new(node, 3, Samples.Hash(Samples.Unique())), new(node, 4, Samples.Hash(Samples.Unique()))], Samples.Now, Ct)).Select(e => e.Index));

            // Act
            AzureTransparencyLog restarted = new(container, fixture.Tables, clock, options);
            indexes.Add((await restarted.AppendAsync(node, 5, Samples.Hash(Samples.Unique()), Samples.Now, Ct)).Index);

            // Assert
            indexes.ShouldBe(
            [
                AzureTransparencyLog.Index(hour, 0, 0),
                AzureTransparencyLog.Index(hour, 0, 1),
                AzureTransparencyLog.Index(hour, 1, 0),
                AzureTransparencyLog.Index(hour, 1, 1),
                AzureTransparencyLog.Index(hour, 1, 2),
            ]);
        }
        finally
        {
            await container.DeleteIfExistsAsync(cancellationToken: CancellationToken.None);
        }
    }

    [Fact]
    public async Task GivenAPoisonQueueThatCannotBeWritten_WhenAnUndecodableMessageIsReceived_ThenTheFailureIsCountedAndTheMessageStays()
    {
        // Arrange: the poison queue is never created, so the move's send fails.
        string name = fixture.Prefix + "f" + Samples.Unique(12);
        QueueClient queue = fixture.Clients.Queues.GetQueueClient(name);
        QueueClient poison = fixture.Clients.Queues.GetQueueClient(name + "-poison");
        AzureAcceptedQueue accepted = new(queue, poison, maxDequeueCount: 5);
        long failures = 0;
        using MeterListener listener = new();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == QueueMetrics.MeterName && instrument.Name == "quorix.queue.poison_move_failures")
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
        {
            foreach (KeyValuePair<string, object?> tag in tags)
            {
                if (tag.Key == "queue" && (string?)tag.Value == name)
                {
                    Interlocked.Add(ref failures, value);
                }
            }
        });
        listener.Start();
        try
        {
            await queue.CreateIfNotExistsAsync(cancellationToken: Ct);
            await queue.SendMessageAsync("not an accepted write", Ct);

            // Act
            IReadOnlyList<QueueMessage<AcceptedWrite>> received = await accepted.ReceiveAsync(32, TimeSpan.FromSeconds(30), Ct);

            // Assert
            received.ShouldBeEmpty();
            Interlocked.Read(ref failures).ShouldBe(1);
            (await queue.GetPropertiesAsync(Ct)).Value.ApproximateMessagesCount.ShouldBe(1);
        }
        finally
        {
            await queue.DeleteIfExistsAsync(CancellationToken.None);
        }
    }

    private static IEnumerable<string> Partitions(Context context) =>
        Enum.GetValues<ContextDimension>().SelectMany(d => context[d].Select(tag => StorageKeys.ContextTagPartition(d, tag)));

    private async Task<List<string>> PointerKeysAsync(string partition, QxId id)
    {
        string value = id.ToString();
        List<string> keys = [];
        await foreach (TableEntity row in fixture.Tables.ByContext.QueryAsync<TableEntity>(e => e.PartitionKey == partition && e.GetString("i") == value, cancellationToken: Ct))
        {
            keys.Add(row.RowKey);
        }

        return keys;
    }
}
