// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Azure;
using Azure.Data.Tables;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.TransparencyLog;

/// <summary>
/// <see cref="ITransparencyLog"/> over append blobs. Each leaf is the 32 raw bytes of a content hash,
/// never an object body; a group of leaves is written as one append block.
/// </summary>
/// <remarks>
/// <para>
/// <b>Blobs.</b> The writer's own clock (its <see cref="TimeProvider"/>, not the caller's time) picks the
/// UTC hour. Each hour has segment blobs <c>yyyy/MM/dd/HH.log</c>, <c>HH-1.log</c>, <c>HH-2.log</c> and so
/// on: when a segment reaches <see cref="AzureTransparencyLogOptions.MaxBlocksPerBlob"/> blocks (or the
/// service answers <c>BlockCountExceedsLimit</c>), or would pass <see cref="AzureTransparencyLogOptions.MaxSegmentBytes"/>,
/// the writer rolls to the next segment. A restarted writer opens the highest existing segment of the hour
/// (or the next one when that is full), never an earlier one, so indexes do not go back after a roll.
/// </para>
/// <para>
/// <b>Indexes.</b> <c>index = ((hour &lt;&lt; 8 | segment) &lt;&lt; 32) | position</c>, where <c>hour</c>
/// counts UTC hours since the Unix epoch, <c>segment</c> is 0–255 and <c>position</c> is the leaf's
/// offset in the segment divided by 32. Indexes are unique and, for one writer whose clock does not run
/// back across an hour boundary, increase in append order; they are not contiguous. Grouping leaves into
/// blocks never changes this scheme, so the log writer can batch (the spec's 200 ms grouping, still to
/// be built in the log-writer worker) without renumbering.
/// </para>
/// <para>
/// <b>Duplicate leaves.</b> The <c>LogLeaves</c> table maps (node, version, hash) to its index and is
/// written after the append, so the blob can hold a hash more than once in two cases: a writer that
/// crashes after appending but before recording the leaf appends it again on retry; and two writers
/// appending the same new leaf concurrently both append it, and the <c>LogLeaves</c> insert decides
/// which index is the leaf's (both callers receive that entry). The extra copy is an unreferenced leaf.
/// Verifiers must tolerate duplicate hashes and treat <c>LogLeaves</c> as the index of record. Running
/// the log writer as a singleton avoids the second case.
/// </para>
/// </remarks>
public sealed class AzureTransparencyLog : ITransparencyLog
{
    /// <summary>Bytes in one leaf.</summary>
    public const int HashBytes = 32;

    /// <summary>Largest segment, so a position always fits in 32 bits (128 GiB, under the service's append-blob limit).</summary>
    public const long MaxSegmentBytesLimit = (1L << PositionBits) * HashBytes;

    /// <summary>Segments one hour may use.</summary>
    public const int MaxSegmentsPerHour = 1 << SegmentBits;

    private const int PositionBits = 32;
    private const int SegmentBits = 8;
    private const string BlockCountExceedsLimit = "BlockCountExceedsLimit";
    private const string MaxBlobSizeConditionNotMet = "MaxBlobSizeConditionNotMet";
    private const string BlobNotFound = "BlobNotFound";

    private readonly BlobContainerClient _container;
    private readonly TableClient _leaves;
    private readonly TimeProvider _clock;
    private readonly AzureTransparencyLogOptions _options;
    private readonly Lock _gate = new();
    private (long Hour, int Segment)? _open;

    public AzureTransparencyLog(BlobContainerClient container, StorageTables tables, TimeProvider clock, AzureTransparencyLogOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(tables);
        ArgumentNullException.ThrowIfNull(clock);
        _options = options ?? new AzureTransparencyLogOptions();
        _options.Validate();
        _container = container;
        _leaves = tables.LogLeaves;
        _clock = clock;
    }

    /// <summary>The blob of one segment of an hour (hours since the Unix epoch).</summary>
    public static string BlobName(long hour, int segment)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(segment);
        string stem = DateTimeOffset.FromUnixTimeSeconds(hour * 3600).UtcDateTime.ToString("yyyy/MM/dd/HH", CultureInfo.InvariantCulture);
        return segment == 0 ? stem + ".log" : $"{stem}-{segment.ToString(CultureInfo.InvariantCulture)}.log";
    }

    /// <summary>The leaf index of a position in a segment of an hour.</summary>
    public static long Index(long hour, int segment, long position)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(hour);
        ArgumentOutOfRangeException.ThrowIfNegative(segment);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(segment, MaxSegmentsPerHour);
        ArgumentOutOfRangeException.ThrowIfNegative(position);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(position, 1L << PositionBits);
        return checked((((hour << SegmentBits) | (long)segment) << PositionBits) | position);
    }

    public async Task<TransparencyLogEntry> AppendAsync(NodeRef node, int? version, ContentHash hash, DateTimeOffset appendedAt, CancellationToken cancellationToken) =>
        (await AppendAsync([new TransparencyLogLeaf(node, version, hash)], appendedAt, cancellationToken))[0];

    public async Task<IReadOnlyList<TransparencyLogEntry>> AppendAsync(IReadOnlyList<TransparencyLogLeaf> leaves, DateTimeOffset appendedAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(leaves);
        foreach (TransparencyLogLeaf leaf in leaves)
        {
            ArgumentNullException.ThrowIfNull(leaf, nameof(leaves));
            ArgumentNullException.ThrowIfNull(leaf.Hash.Value, nameof(leaves));
        }

        // One slot per distinct leaf, in first-occurrence order.
        List<Slot> distinct = [.. leaves.Select(Slot.Of).DistinctBy(s => s.Key)];
        TableEntity?[] existing = new TableEntity?[distinct.Count];
        await Parallel.ForEachAsync(
            Enumerable.Range(0, distinct.Count),
            new ParallelOptions { MaxDegreeOfParallelism = _options.MaxParallelReads, CancellationToken = cancellationToken },
            async (i, ct) => existing[i] = await _leaves.GetAsync(distinct[i].PartitionKey, distinct[i].RowKey, ct));

        Dictionary<(string, string), TransparencyLogEntry> entries = [];
        List<Slot> pending = [];
        for (int i = 0; i < distinct.Count; i++)
        {
            if (existing[i] is { } row)
            {
                entries[distinct[i].Key] = ToEntry(row, distinct[i].Leaf);
            }
            else
            {
                pending.Add(distinct[i]);
            }
        }

        DateTimeOffset at = new(appendedAt.UtcTicks, TimeSpan.Zero);
        int leavesPerBlock = (int)Math.Min(_options.MaxLeavesPerBlock, _options.MaxSegmentBytes / HashBytes);
        foreach (Slot[] block in pending.Chunk(leavesPerBlock))
        {
            long[] indexes = await AppendBlockAsync([.. block.Select(s => s.Leaf.Hash)], cancellationToken);
            for (int j = 0; j < block.Length; j++)
            {
                entries[block[j].Key] = await RecordAsync(block[j], indexes[j], at, cancellationToken);
            }
        }

        return [.. leaves.Select(l => entries[Slot.Of(l).Key])];
    }

    /// <summary>Appends the hashes as one block to the open segment and returns their indexes.</summary>
    private async Task<long[]> AppendBlockAsync(IReadOnlyList<ContentHash> hashes, CancellationToken cancellationToken)
    {
        byte[] bytes = new byte[hashes.Count * HashBytes];
        for (int i = 0; i < hashes.Count; i++)
        {
            Convert.FromHexString(hashes[i].Value).CopyTo(bytes, i * HashBytes);
        }

        long hour = _clock.GetUtcNow().ToUnixTimeSeconds() / 3600;
        AppendBlobAppendBlockOptions append = new() { Conditions = new AppendBlobRequestConditions { IfMaxSizeLessThanOrEqual = _options.MaxSegmentBytes } };
        while (true)
        {
            int segment = await OpenSegmentAsync(hour, cancellationToken);
            AppendBlobClient blob = _container.GetAppendBlobClient(BlobName(hour, segment));
            try
            {
                using MemoryStream content = new(bytes, writable: false);
                Response<BlobAppendInfo> appended = await blob.AppendBlockAsync(content, append, cancellationToken);
                if (appended.Value.BlobCommittedBlockCount >= _options.MaxBlocksPerBlob)
                {
                    Roll(hour, segment);
                }

                long first = long.Parse(appended.Value.BlobAppendOffset, NumberStyles.None, CultureInfo.InvariantCulture) / HashBytes;
                return [.. Enumerable.Range(0, hashes.Count).Select(i => Index(hour, segment, first + i))];
            }
            catch (RequestFailedException exception) when (exception.ErrorCode == BlobNotFound)
            {
                await blob.CreateIfNotExistsAsync(cancellationToken: cancellationToken);
            }
            catch (RequestFailedException exception) when (exception.ErrorCode is BlockCountExceedsLimit or MaxBlobSizeConditionNotMet)
            {
                Roll(hour, segment);
            }
        }
    }

    /// <summary>
    /// The segment to append to: cached for the current hour; otherwise the highest existing segment of the
    /// hour, or the next one when that is full. Never an earlier segment, which could still have room after
    /// a size roll and would hand out lower indexes than those already given.
    /// </summary>
    private async Task<int> OpenSegmentAsync(long hour, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_open is { } open && open.Hour == hour)
            {
                return open.Segment;
            }
        }

        int segment = 0;
        string stem = BlobName(hour, 0)[..^".log".Length];
        BlobItem? highest = null;
        await foreach (BlobItem item in _container.GetBlobsAsync(BlobTraits.None, BlobStates.None, stem, cancellationToken))
        {
            if (SegmentOf(stem, item.Name) is { } found && (highest is null || found > segment))
            {
                segment = found;
                highest = item;
            }
        }

        if (highest is not null)
        {
            BlobProperties properties = await _container.GetAppendBlobClient(highest.Name).GetPropertiesAsync(cancellationToken: cancellationToken);
            if (properties.BlobCommittedBlockCount >= _options.MaxBlocksPerBlob || properties.ContentLength + HashBytes > _options.MaxSegmentBytes)
            {
                segment = NextSegment(segment);
            }
        }

        lock (_gate)
        {
            if (_open is not { } open || open.Hour != hour || open.Segment < segment)
            {
                _open = (hour, segment);
            }

            return _open.Value.Segment;
        }
    }

    /// <summary>The segment number of a blob of this hour (<c>HH.log</c> is 0, <c>HH-n.log</c> is n); null for other names.</summary>
    private static int? SegmentOf(string stem, string name)
    {
        if (name == stem + ".log")
        {
            return 0;
        }

        string prefix = stem + "-";
        return name.StartsWith(prefix, StringComparison.Ordinal)
            && name.EndsWith(".log", StringComparison.Ordinal)
            && int.TryParse(name.AsSpan(prefix.Length, name.Length - prefix.Length - ".log".Length), NumberStyles.None, CultureInfo.InvariantCulture, out int n)
            && n > 0
                ? n
                : null;
    }

    private void Roll(long hour, int fullSegment)
    {
        lock (_gate)
        {
            if (_open is not { } open || open.Hour != hour || open.Segment <= fullSegment)
            {
                _open = (hour, NextSegment(fullSegment));
            }
        }
    }

    private static int NextSegment(int segment) =>
        segment + 1 < MaxSegmentsPerHour
            ? segment + 1
            : throw new InvalidOperationException($"The transparency log used all {MaxSegmentsPerHour} segments of this hour.");

    public async Task<IReadOnlyList<TransparencyLogEntry>> FindAsync(NodeRef node, int? version, CancellationToken cancellationToken)
    {
        string prefix = StorageKeys.LogLeafPrefix(version);
        List<TableEntity> rows = await _leaves.QueryPrefixAsync(StorageKeys.NodePartition(node), prefix, cancellationToken);
        return
        [
            .. rows.Select(row => ContentHash.TryParse(row.RowKey[prefix.Length..], out ContentHash hash)
                    ? ToEntry(row, new TransparencyLogLeaf(node, version, hash))
                    : throw new InvalidOperationException($"Log leaf {row.PartitionKey}/{row.RowKey} has a malformed hash."))
                .OrderBy(e => e.Index),
        ];
    }

    /// <summary>Records the leaf's index; when another writer recorded the leaf first, returns theirs.</summary>
    private async Task<TransparencyLogEntry> RecordAsync(Slot slot, long index, DateTimeOffset at, CancellationToken cancellationToken)
    {
        TableEntity row = new(slot.PartitionKey, slot.RowKey) { ["ix"] = index, ["at"] = Values.Ticks(at) };
        if (await _leaves.TryAddAsync(row, cancellationToken) is not null)
        {
            return new TransparencyLogEntry(index, slot.Leaf.Node, slot.Leaf.Version, slot.Leaf.Hash, at);
        }

        TableEntity winner = await _leaves.GetAsync(slot.PartitionKey, slot.RowKey, cancellationToken)
            ?? throw new InvalidOperationException($"Log leaf {slot.PartitionKey}/{slot.RowKey} reported as existing but cannot be read.");
        return ToEntry(winner, slot.Leaf);
    }

    private static TransparencyLogEntry ToEntry(TableEntity row, TransparencyLogLeaf leaf) =>
        new(Values.Long(row, "ix"), leaf.Node, leaf.Version, leaf.Hash, Values.Time(row, "at"));

    private sealed record Slot(string PartitionKey, string RowKey, TransparencyLogLeaf Leaf)
    {
        public (string, string) Key => (PartitionKey, RowKey);

        public static Slot Of(TransparencyLogLeaf leaf) => new(StorageKeys.NodePartition(leaf.Node), StorageKeys.LogLeafRow(leaf.Version, leaf.Hash), leaf);
    }
}
