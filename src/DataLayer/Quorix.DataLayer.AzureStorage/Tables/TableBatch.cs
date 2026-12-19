// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;

namespace Quorix.DataLayer.AzureStorage.Tables;

/// <summary>
/// Limits of an entity group transaction: one partition, at most 100 entities and 4 MiB. A batch is
/// checked before it is sent, so an oversized object fails fast with a clear message and nothing is written.
/// </summary>
internal static class TableBatch
{
    public const int MaxEntities = 100;
    public const long MaxBytes = 4L * 1024 * 1024;
    public const long MaxEntityBytes = 1024 * 1024;

    /// <exception cref="ArgumentException">The batch spans partitions or exceeds a limit.</exception>
    public static void Validate(IReadOnlyCollection<TableTransactionAction> actions)
    {
        ArgumentNullException.ThrowIfNull(actions);
        if (actions.Count > MaxEntities)
        {
            throw new ArgumentException($"A table batch holds at most {MaxEntities} entities; this one has {actions.Count}.", nameof(actions));
        }

        if (actions.Select(a => a.Entity.PartitionKey).Distinct(StringComparer.Ordinal).Count() > 1)
        {
            throw new ArgumentException("A table batch must stay in one partition.", nameof(actions));
        }

        long total = 0;
        foreach (TableTransactionAction action in actions)
        {
            long size = EstimateBytes(action.Entity);
            if (size > MaxEntityBytes)
            {
                throw new ArgumentException($"Entity {action.Entity.PartitionKey}/{action.Entity.RowKey} is about {size} bytes; an entity holds at most {MaxEntityBytes}.", nameof(actions));
            }

            total += size;
        }

        if (total > MaxBytes)
        {
            throw new ArgumentException($"A table batch holds at most {MaxBytes} bytes; this one is about {total}.", nameof(actions));
        }
    }

    /// <summary>
    /// The service's size accounting: 4 bytes plus each key's UTF-16 length, and per property 8 bytes
    /// plus the name's UTF-16 length plus the value (UTF-16 strings, 8 bytes for numbers and times).
    /// </summary>
    public static long EstimateBytes(ITableEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        long size = 4 + (2L * (entity.PartitionKey.Length + entity.RowKey.Length));
        if (entity is TableEntity properties)
        {
            foreach ((string name, object? value) in properties)
            {
                if (name is "PartitionKey" or "RowKey" or "Timestamp" or "odata.etag")
                {
                    continue;
                }

                size += 8 + (2L * name.Length) + value switch
                {
                    string s => 4 + (2L * s.Length),
                    byte[] b => 4 + b.Length,
                    bool => 1,
                    int => 4,
                    null => 0,
                    _ => 8,
                };
            }
        }

        return size;
    }
}
