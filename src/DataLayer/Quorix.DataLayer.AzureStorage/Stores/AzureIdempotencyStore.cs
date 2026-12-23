// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure;
using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Queues;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="IIdempotencyStore"/> in <c>Idempotency</c>: partition the agent ID, row the SHA-256 of the
/// caller's key. Properties: <c>r</c> request hash, <c>t</c> started and <c>x</c> expiry ticks, and once
/// complete <c>c</c> status, <c>ct</c> content type, <c>b</c> body (binary, at most 32 KiB), <c>l</c>
/// Location and <c>ra</c> Retry-After. A noted write is <c>w</c> (the accepted-write message, as queued)
/// and <c>wc</c> (its children, space-separated); <c>q</c> is the ID of its quota charge.
/// </summary>
public sealed class AzureIdempotencyStore(StorageTables tables) : IIdempotencyStore
{
    private const int MaxAttempts = 8;

    private static readonly AcceptedWriteCodec Codec = new();

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<IdempotencyStart> TryStartAsync(IdempotencyRecord pending, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pending);
        TableEntity entity = Write(pending);
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            TableEntity? stored = await _tables.Idempotency.GetAsync(entity.PartitionKey, entity.RowKey, cancellationToken);
            if (stored is null)
            {
                if (await _tables.Idempotency.TryAddAsync(entity, cancellationToken) is { } added)
                {
                    return new IdempotencyStart(true, new Versioned<IdempotencyRecord>(pending, added));
                }

                continue;
            }

            // An unexpired record holds its key. So does a noted write that never got a response, against any
            // other request: only a retry of the same request may resume it.
            IdempotencyRecord earlier = Read(pending.AgentId, stored);
            if (earlier.ExpiresAt > now || (earlier is { Write: not null, Response: null } && earlier.RequestHash != pending.RequestHash))
            {
                return new IdempotencyStart(false, new Versioned<IdempotencyRecord>(earlier, stored.Token()));
            }

            // The earlier record has expired: take the key over, unless someone else does first.
            IdempotencyRecord started = pending.TakingOver(earlier);
            if ((await _tables.Idempotency.TryReplaceAsync(Write(started), stored.Token(), cancellationToken)).Version is { } replaced)
            {
                return new IdempotencyStart(true, new Versioned<IdempotencyRecord>(started, replaced));
            }
        }

        throw new InvalidOperationException("The idempotency key is too contended; retry the request.");
    }

    public Task<ConditionalWriteResult> CompleteAsync(IdempotencyRecord completed, VersionToken expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(completed);
        return _tables.Idempotency.TryReplaceAsync(Write(completed), expected, cancellationToken);
    }

    public Task AbandonAsync(QxId agentId, ContentHash key, VersionToken expected, CancellationToken cancellationToken) =>
        _tables.Idempotency.DeleteIfUnchangedAsync(
            new TableEntity(StorageKeys.ObjectPartition(agentId), key.Value) { ETag = new ETag(expected.Value) },
            cancellationToken);

    public async Task<int> PurgeExpiredAsync(QxId agentId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        string partition = StorageKeys.ObjectPartition(agentId);
        long ticks = Values.Ticks(now);
        int deleted = 0;
        await foreach (TableEntity row in _tables.Idempotency.QueryAsync<TableEntity>(
            TableClient.CreateQueryFilter($"PartitionKey eq {partition} and x le {ticks}"), maxPerPage: IIdempotencyStore.PurgeBatch, select: ["PartitionKey", "RowKey", "x", "t", "c", "w", "q"], cancellationToken: cancellationToken))
        {
            // As IdempotencyRecord.IsPurgeable, on the few properties read: a retry can still carry this one on. By value, not
            // by key: a selected property that the row does not have can come back as null.
            if ((row["w"] is not null || row["q"] is not null) && row["c"] is null && Values.Time(row, "t") + IdempotencyRecord.Retention > now)
            {
                continue;
            }

            await _tables.Idempotency.DeleteIfUnchangedAsync(row, cancellationToken);
            if (++deleted >= IIdempotencyStore.PurgeBatch)
            {
                break;
            }
        }

        return deleted;
    }

    private static TableEntity Write(IdempotencyRecord record)
    {
        TableEntity entity = new(StorageKeys.ObjectPartition(record.AgentId), record.Key.Value)
        {
            ["r"] = record.RequestHash.Value,
            ["t"] = Values.Ticks(record.StartedAt),
            ["x"] = Values.Ticks(record.ExpiresAt),
        };
        if (record.Response is { } response)
        {
            entity["c"] = response.StatusCode;
            entity["ct"] = response.ContentType;
            entity["b"] = response.Body.ToArray();
            entity["l"] = response.Location;
            entity["ra"] = response.RetryAfter;
        }

        if (record.Write is { } write)
        {
            entity["w"] = Codec.Encode(write.Accepted);
            entity["wc"] = string.Join(' ', write.Children);
        }

        entity["q"] = record.ChargeId;
        return entity.Pruned();
    }

    private static IdempotencyRecord Read(QxId agentId, TableEntity row) =>
        new(
            agentId,
            ContentHash.TryParse(row.RowKey, out ContentHash key) ? key : throw new InvalidDataException($"Row key {row.RowKey} is not a key hash."),
            Values.Hash(row, "r"),
            Values.Time(row, "t"),
            Values.Time(row, "x"))
        {
            Response = row.GetInt32("c") is { } status
                ? new IdempotentResponse(status, row.GetString("ct"), [.. row.GetBinary("b") ?? []]) { Location = row.GetString("l"), RetryAfter = row.GetString("ra") }
                : null,
            Write = row.GetString("w") is { Length: > 0 } accepted
                ? new IdempotentWrite(Codec.Decode(accepted))
                {
                    Children = [.. (row.GetString("wc") ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(NodeRef.Parse)],
                }
                : null,
            ChargeId = row.GetGuid("q"),
        };
}
