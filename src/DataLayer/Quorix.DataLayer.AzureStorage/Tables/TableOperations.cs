// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Text;
using System.Text;
using Azure;
using Azure.Data.Tables;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Tables;

/// <summary>
/// The table operations every store is built from, with the service's status codes mapped to the
/// Domain's outcomes: 409 <c>EntityAlreadyExists</c> on insert is "already exists", 412 on a conditional
/// write is a stale token, 404 <c>ResourceNotFound</c> is "not found". Any other failure (a missing table,
/// for one) is an infrastructure fault and propagates.
/// </summary>
internal static class TableOperations
{
    private const int NotFound = 404;
    private const int Conflict = 409;
    private const int PreconditionFailed = 412;
    private const string EntityAlreadyExists = "EntityAlreadyExists";
    private const string ResourceNotFound = "ResourceNotFound";
    private const string ContinuationPrefix = "q1.";

    /// <summary>Point read; null when absent.</summary>
    public static async Task<TableEntity?> GetAsync(this TableClient table, string partitionKey, string rowKey, CancellationToken cancellationToken)
    {
        NullableResponse<TableEntity> response = await table.GetEntityIfExistsAsync<TableEntity>(partitionKey, rowKey, cancellationToken: cancellationToken);
        return response.HasValue ? response.Value : null;
    }

    /// <summary>Insert-if-absent. Returns the new token, or null when an entity already has the key.</summary>
    public static async Task<VersionToken?> TryAddAsync(this TableClient table, TableEntity entity, CancellationToken cancellationToken)
    {
        try
        {
            Response response = await table.AddEntityAsync(entity, cancellationToken);
            return Token(response);
        }
        catch (RequestFailedException exception) when (exception.Status == Conflict && exception.ErrorCode == EntityAlreadyExists)
        {
            return null;
        }
    }

    /// <summary>Replaces the entity only if its stored ETag is <paramref name="expected"/>.</summary>
    public static async Task<ConditionalWriteResult> TryReplaceAsync(this TableClient table, TableEntity entity, VersionToken expected, CancellationToken cancellationToken)
    {
        try
        {
            Response response = await table.UpdateEntityAsync(entity, new ETag(expected.Value), TableUpdateMode.Replace, cancellationToken);
            return ConditionalWriteResult.Updated(Token(response));
        }
        catch (RequestFailedException exception) when (exception.Status == PreconditionFailed)
        {
            return ConditionalWriteResult.PreconditionFailed;
        }
        catch (RequestFailedException exception) when (exception.Status == NotFound && exception.ErrorCode == ResourceNotFound)
        {
            return ConditionalWriteResult.NotFound;
        }
    }

    /// <summary>
    /// Inserts when <paramref name="expected"/> is null (refused if the key exists) and otherwise replaces
    /// with the ETag, as the Domain's <c>Save*Async(…, VersionToken? expected)</c> methods specify.
    /// </summary>
    public static async Task<ConditionalWriteResult> SaveAsync(this TableClient table, TableEntity entity, VersionToken? expected, CancellationToken cancellationToken)
    {
        if (expected is { } token)
        {
            return await table.TryReplaceAsync(entity, token, cancellationToken);
        }

        return await table.TryAddAsync(entity, cancellationToken) is { } added
            ? ConditionalWriteResult.Updated(added)
            : ConditionalWriteResult.PreconditionFailed;
    }

    /// <summary>Deletes; an absent entity is not an error.</summary>
    public static async Task DeleteIfExistsAsync(this TableClient table, string partitionKey, string rowKey, CancellationToken cancellationToken)
    {
        try
        {
            await table.DeleteEntityAsync(partitionKey, rowKey, ETag.All, cancellationToken);
        }
        catch (RequestFailedException exception) when (exception.Status == NotFound && exception.ErrorCode == ResourceNotFound)
        {
            // Already gone: deletion is idempotent.
        }
    }

    /// <summary>
    /// Deletes the entity only if it is unchanged since <paramref name="entity"/> was read: a repair that
    /// must not remove a row someone rewrote meanwhile. Gone or changed is not an error.
    /// </summary>
    public static async Task DeleteIfUnchangedAsync(this TableClient table, TableEntity entity, CancellationToken cancellationToken)
    {
        try
        {
            await table.DeleteEntityAsync(entity.PartitionKey, entity.RowKey, entity.ETag, cancellationToken);
        }
        catch (RequestFailedException exception) when ((exception.Status == NotFound && exception.ErrorCode == ResourceNotFound) || exception.Status == PreconditionFailed)
        {
            // Already gone, or rewritten since it was read (then it is no longer the stale row).
        }
    }

    /// <summary>Every entity whose row key starts with <paramref name="prefix"/> in one partition, in key order.</summary>
    public static async Task<List<TableEntity>> QueryPrefixAsync(this TableClient table, string partitionKey, string prefix, CancellationToken cancellationToken)
    {
        List<TableEntity> entities = [];
        await foreach (TableEntity entity in table.QueryAsync<TableEntity>(PrefixFilter(partitionKey, prefix), cancellationToken: cancellationToken))
        {
            entities.Add(entity);
        }

        return entities;
    }

    /// <summary>
    /// One page of the entities of a partition whose row key starts with <paramref name="prefix"/> (all
    /// of them when it is null), in key order. The continuation token wraps the service's token in a
    /// versioned envelope (<c>q1.</c> + Base64Url); a token not in that form raises <see cref="ArgumentException"/>.
    /// </summary>
    public static async Task<Domain.Storage.Page<TableEntity>> QueryPageAsync(
        this TableClient table,
        string partitionKey,
        string? prefix,
        int limit,
        string? continuationToken,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        string? serviceToken = continuationToken is null ? null : UnwrapContinuation(continuationToken);
        string filter = prefix is null
            ? TableClient.CreateQueryFilter($"PartitionKey eq {partitionKey}")
            : PrefixFilter(partitionKey, prefix);
        AsyncPageable<TableEntity> query = table.QueryAsync<TableEntity>(filter, maxPerPage: limit, cancellationToken: cancellationToken);
        await foreach (Azure.Page<TableEntity> page in query.AsPages(serviceToken, limit))
        {
            return new Domain.Storage.Page<TableEntity>(page.Values, page.ContinuationToken is null ? null : WrapContinuation(page.ContinuationToken));
        }

        return new Domain.Storage.Page<TableEntity>([], null);
    }

    private static string WrapContinuation(string serviceToken) =>
        ContinuationPrefix + Base64Url.EncodeToString(Encoding.UTF8.GetBytes(serviceToken));

    /// <summary>The service token: next partition key and next row key, separated by one space.</summary>
    private static string UnwrapContinuation(string continuationToken)
    {
        if (continuationToken.StartsWith(ContinuationPrefix, StringComparison.Ordinal)
            && Base64Url.IsValid(continuationToken.AsSpan(ContinuationPrefix.Length)))
        {
            string decoded = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(continuationToken.AsSpan(ContinuationPrefix.Length)));
            string[] parts = decoded.Split(' ');
            if (parts.Length == 2)
            {
                return decoded;
            }
        }

        throw new ArgumentException("The continuation token is not one this store returned.", nameof(continuationToken));
    }

    /// <summary>The entity's concurrency token.</summary>
    public static VersionToken Token(this TableEntity entity) => new(entity.ETag.ToString());

    /// <summary>
    /// True when the two entities hold the same data properties (keys, timestamp and ETag aside): tells a
    /// replayed insert from a conflicting one when the object has no content hash.
    /// </summary>
    public static bool SameContent(TableEntity stored, TableEntity candidate)
    {
        List<string> storedKeys = [.. stored.Keys.Where(IsData).Order(StringComparer.Ordinal)];
        List<string> candidateKeys = [.. candidate.Keys.Where(IsData).Order(StringComparer.Ordinal)];
        return storedKeys.SequenceEqual(candidateKeys, StringComparer.Ordinal)
            && storedKeys.All(k => Equals(stored[k], candidate[k]));
    }

    private static string PrefixFilter(string partitionKey, string prefix) =>
        TableClient.CreateQueryFilter($"PartitionKey eq {partitionKey} and RowKey ge {prefix} and RowKey lt {StorageKeys.PrefixEnd(prefix)}");

    private static VersionToken Token(Response response) =>
        response.Headers.ETag is { } etag ? new VersionToken(etag.ToString()) : throw new InvalidOperationException("The table service returned no ETag.");

    private static bool IsData(string key) =>
        key is not ("PartitionKey" or "RowKey" or "Timestamp" or "odata.etag")
        && !key.EndsWith("@odata.type", StringComparison.Ordinal);
}
