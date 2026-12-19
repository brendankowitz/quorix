// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Tables;

/// <summary>The idempotent write patterns: immutable inserts and versioned publishes.</summary>
internal static class Writes
{
    /// <summary>Lost races on a head row are retried this many times before the write fails.</summary>
    private const int MaxAttempts = 8;

    /// <summary>
    /// Inserts an immutable row carrying its content hash in property <c>h</c>. Replaying the same hash is
    /// <see cref="WriteOutcome.AlreadyExists"/>; another hash under the key is <see cref="WriteOutcome.Conflict"/>.
    /// </summary>
    public static async Task<WriteOutcome> InsertImmutableAsync(TableClient table, TableEntity entity, ContentHash hash, CancellationToken cancellationToken)
    {
        if (await table.TryAddAsync(entity, cancellationToken) is not null)
        {
            return WriteOutcome.Created;
        }

        TableEntity stored = await table.GetAsync(entity.PartitionKey, entity.RowKey, cancellationToken)
            ?? throw new InvalidOperationException($"{entity.PartitionKey}/{entity.RowKey} reported as existing but cannot be read.");
        return Values.Hash(stored, "h") == hash ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict;
    }

    /// <summary>
    /// Inserts a row that has no content hash. Replaying identical data properties is
    /// <see cref="WriteOutcome.AlreadyExists"/>; different data under the key is <see cref="WriteOutcome.Conflict"/>.
    /// </summary>
    public static async Task<WriteOutcome> InsertComparingAsync(TableClient table, TableEntity entity, CancellationToken cancellationToken)
    {
        if (await table.TryAddAsync(entity, cancellationToken) is not null)
        {
            return WriteOutcome.Created;
        }

        TableEntity stored = await table.GetAsync(entity.PartitionKey, entity.RowKey, cancellationToken)
            ?? throw new InvalidOperationException($"{entity.PartitionKey}/{entity.RowKey} reported as existing but cannot be read.");
        return TableOperations.SameContent(stored, entity) ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict;
    }

    /// <summary>
    /// Publishes one version of a versioned object in one transaction in its partition: the version row
    /// (with hash <c>h</c>), its <paramref name="children"/> and the head (<c>v</c> = latest version), which
    /// moves forward only. Either all are stored or none are. A replay of the same hash is
    /// <see cref="WriteOutcome.AlreadyExists"/>; another hash for the stored version is <see cref="WriteOutcome.Conflict"/>.
    /// </summary>
    /// <exception cref="ArgumentException">The batch exceeds the transaction limits; nothing is written.</exception>
    public static async Task<WriteOutcome> PublishVersionAsync(
        TableClient table,
        TableEntity versionRow,
        IReadOnlyList<TableEntity> children,
        int version,
        ContentHash hash,
        CancellationToken cancellationToken)
    {
        string partitionKey = versionRow.PartitionKey;
        for (int attempt = 1; ; attempt++)
        {
            TableEntity? stored = await table.GetAsync(partitionKey, versionRow.RowKey, cancellationToken);
            if (stored is not null)
            {
                return Values.Hash(stored, "h") == hash ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict;
            }

            List<TableTransactionAction> actions = [new(TableTransactionActionType.Add, versionRow)];
            actions.AddRange(children.Select(c => new TableTransactionAction(TableTransactionActionType.Add, c)));
            TableEntity head = new(partitionKey, StorageKeys.Head) { ["v"] = version };
            TableEntity? storedHead = await table.GetAsync(partitionKey, StorageKeys.Head, cancellationToken);
            if (storedHead is null)
            {
                actions.Add(new TableTransactionAction(TableTransactionActionType.Add, head));
            }
            else if (Values.Int(storedHead, "v") < version)
            {
                actions.Add(new TableTransactionAction(TableTransactionActionType.UpdateReplace, head, storedHead.ETag));
            }

            TableBatch.Validate(actions);
            try
            {
                await table.SubmitTransactionAsync(actions, cancellationToken);
                return WriteOutcome.Created;
            }
            catch (TableTransactionFailedException exception) when (exception.Status is 409 or 412 && attempt < MaxAttempts)
            {
                // A concurrent writer stored this version or moved the head first. Re-read and decide again.
            }
        }
    }
}
