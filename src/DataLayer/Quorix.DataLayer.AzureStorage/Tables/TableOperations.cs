// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Text;
using System.Security.Cryptography;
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
    private const string UpdateConditionNotSatisfied = "UpdateConditionNotSatisfied";
    private const string ContinuationPrefix = "q2.";
    private const int ScopeTagLength = 12;

    /// <summary>Point read; null when absent.</summary>
    public static Task<TableEntity?> GetAsync(this TableClient table, string partitionKey, string rowKey, CancellationToken cancellationToken) =>
        GetAsync(table, partitionKey, rowKey, select: null, cancellationToken);

    /// <summary>Point read of the named properties only; null when absent.</summary>
    public static async Task<TableEntity?> GetAsync(this TableClient table, string partitionKey, string rowKey, IEnumerable<string>? select, CancellationToken cancellationToken)
    {
        NullableResponse<TableEntity> response = await table.GetEntityIfExistsAsync<TableEntity>(partitionKey, rowKey, select, cancellationToken);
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
    /// Deletes the entity only if it is unchanged since <paramref name="entity"/> was read, and says which happened:
    /// deleted (<see cref="ConditionalWriteStatus.Updated"/>), already gone, or changed meanwhile.
    /// </summary>
    public static async Task<ConditionalWriteStatus> TryDeleteAsync(this TableClient table, TableEntity entity, CancellationToken cancellationToken)
    {
        try
        {
            await table.DeleteEntityAsync(entity.PartitionKey, entity.RowKey, entity.ETag, cancellationToken);
            return ConditionalWriteStatus.Updated;
        }
        catch (RequestFailedException exception) when (exception.Status == NotFound && exception.ErrorCode == ResourceNotFound)
        {
            return ConditionalWriteStatus.NotFound;
        }
        catch (RequestFailedException exception) when (exception.Status == PreconditionFailed)
        {
            return ConditionalWriteStatus.PreconditionFailed;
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

    /// <summary>Every entity of one partition with <paramref name="from"/> &lt;= row key &lt; <paramref name="before"/>, in key order.</summary>
    public static async Task<List<TableEntity>> QueryRangeAsync(this TableClient table, string partitionKey, string from, string before, CancellationToken cancellationToken)
    {
        List<TableEntity> entities = [];
        string filter = TableClient.CreateQueryFilter($"PartitionKey eq {partitionKey} and RowKey ge {from} and RowKey lt {before}");
        await foreach (TableEntity entity in table.QueryAsync<TableEntity>(filter, cancellationToken: cancellationToken))
        {
            entities.Add(entity);
        }

        return entities;
    }

    /// <summary>
    /// One page of the entities of a partition whose row key starts with <paramref name="prefix"/> (all
    /// of them when it is null), in key order. The continuation token wraps the service's token in a
    /// versioned envelope (<c>q2.</c> + Base64Url) bound to the query: it carries a tag of the table,
    /// partition and prefix (the service's own token encodes its keys, so it cannot be compared directly). A token
    /// from another query, store or partition, or not in that form, raises <see cref="ArgumentException"/>
    /// instead of silently starting the scan somewhere else.
    /// </summary>
    /// <remarks>
    /// The tag is a hash, not a MAC: a caller who knows the query can still mint a token that starts this
    /// same query at a row of its choosing. That only skips rows the caller could read anyway; callers that
    /// hand tokens to agents must still re-apply the caller's view on every page.
    /// </remarks>
    public static async Task<Domain.Storage.Page<TableEntity>> QueryPageAsync(
        this TableClient table,
        string partitionKey,
        string? prefix,
        int limit,
        string? continuationToken,
        CancellationToken cancellationToken)
    {
        string filter = prefix is null
            ? TableClient.CreateQueryFilter($"PartitionKey eq {partitionKey}")
            : PrefixFilter(partitionKey, prefix);
        return await table.QueryFilteredPageAsync(filter, $"{partitionKey}\n{prefix}", limit, continuationToken, cancellationToken);
    }

    /// <summary>
    /// One page of a query by any <paramref name="filter"/> (null reads the whole table), with a continuation token bound to <paramref name="scope"/>
    /// (a string naming the query, its partition and arguments), so a token from another query is refused. A filter
    /// that spans partitions scans: the service may return a page with no entities and a token.
    /// </summary>
    public static async Task<Domain.Storage.Page<TableEntity>> QueryFilteredPageAsync(
        this TableClient table,
        string? filter,
        string scope,
        int limit,
        string? continuationToken,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        byte[] tag = ScopeTag(table.Name, scope);

        // The service's token is its encoded next partition key and next row key, separated by one space.
        string? serviceToken = continuationToken is null ? null : UnwrapContinuation(continuationToken, tag);
        if (continuationToken is not null && serviceToken?.Split(' ').Length != 2)
        {
            throw NotOurs(nameof(continuationToken));
        }

        AsyncPageable<TableEntity> query = table.QueryAsync<TableEntity>(filter, maxPerPage: limit, cancellationToken: cancellationToken);
        await foreach (Azure.Page<TableEntity> page in query.AsPages(serviceToken, limit))
        {
            return new Domain.Storage.Page<TableEntity>(page.Values, page.ContinuationToken is null ? null : WrapContinuation(page.ContinuationToken, tag));
        }

        return new Domain.Storage.Page<TableEntity>([], null);
    }

    /// <summary>
    /// A continuation token for a list that pages by its own <paramref name="position"/> instead of the service's token,
    /// in the same envelope and bound to the table and <paramref name="scope"/> in the same way.
    /// </summary>
    public static string WriteToken(this TableClient table, string scope, string position) =>
        WrapContinuation(position, ScopeTag(table.Name, scope));

    /// <summary>The position in a token from <see cref="WriteToken"/>.</summary>
    /// <exception cref="ArgumentException">The token is not one written for this table and <paramref name="scope"/>.</exception>
    public static string ReadToken(this TableClient table, string scope, string continuationToken) =>
        UnwrapContinuation(continuationToken, ScopeTag(table.Name, scope)) ?? throw NotOurs(nameof(continuationToken));

    private static byte[] ScopeTag(string table, string scope) =>
        SHA256.HashData(Encoding.UTF8.GetBytes($"{table}\n{scope}"))[..ScopeTagLength];

    private static string WrapContinuation(string serviceToken, byte[] scope) =>
        ContinuationPrefix + Base64Url.EncodeToString([.. scope, .. Encoding.UTF8.GetBytes(serviceToken)]);

    private static ArgumentException NotOurs(string parameter) =>
        new("The continuation token is not one this query returned; pass back the token from the previous page of the same list unchanged.", parameter);

    /// <summary>What <see cref="WrapContinuation"/> wrapped, or null when the token is malformed or bound to another query.</summary>
    private static string? UnwrapContinuation(string continuationToken, byte[] scope)
    {
        if (continuationToken.StartsWith(ContinuationPrefix, StringComparison.Ordinal)
            && Base64Url.IsValid(continuationToken.AsSpan(ContinuationPrefix.Length)))
        {
            byte[] decoded = Base64Url.DecodeFromChars(continuationToken.AsSpan(ContinuationPrefix.Length));
            if (decoded.Length > ScopeTagLength && decoded.AsSpan(0, ScopeTagLength).SequenceEqual(scope))
            {
                return Encoding.UTF8.GetString(decoded.AsSpan(ScopeTagLength));
            }
        }

        return null;
    }

    /// <summary>
    /// Submits one transaction; false when a row it reads as absent appeared, or one it expects changed or went
    /// (entity-level 404 <c>ResourceNotFound</c>, 409 <c>EntityAlreadyExists</c>, 412 <c>UpdateConditionNotSatisfied</c>),
    /// so the caller reads again. Other faults propagate, a missing table (404 <c>TableNotFound</c>) or a table being
    /// deleted (409 <c>TableBeingDeleted</c>) included: those are outages, not lost races.
    /// </summary>
    public static async Task<bool> TrySubmitAsync(this TableClient table, IReadOnlyList<TableTransactionAction> actions, CancellationToken cancellationToken) =>
        await table.SubmitOrLoseAsync(actions, cancellationToken) is not null;

    /// <summary>As <see cref="TrySubmitAsync"/>, with the service's response to each action, in order (its new ETag); null for false.</summary>
    public static async Task<IReadOnlyList<Response>?> SubmitOrLoseAsync(this TableClient table, IReadOnlyList<TableTransactionAction> actions, CancellationToken cancellationToken)
    {
        try
        {
            return (await table.SubmitTransactionAsync(actions, cancellationToken)).Value;
        }
        catch (TableTransactionFailedException exception) when (IsLostRace(exception))
        {
            return null;
        }
    }

    private static bool IsLostRace(RequestFailedException exception) =>
        (exception.Status, exception.ErrorCode) is (NotFound, ResourceNotFound) or (Conflict, EntityAlreadyExists) or (PreconditionFailed, UpdateConditionNotSatisfied);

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

    internal static string PrefixFilter(string partitionKey, string prefix) =>
        TableClient.CreateQueryFilter($"PartitionKey eq {partitionKey} and RowKey ge {prefix} and RowKey lt {StorageKeys.PrefixEnd(prefix)}");

    private static VersionToken Token(Response response) =>
        response.Headers.ETag is { } etag ? new VersionToken(etag.ToString()) : throw new InvalidOperationException("The table service returned no ETag.");

    private static bool IsData(string key) =>
        key is not ("PartitionKey" or "RowKey" or "Timestamp" or "odata.etag")
        && !key.EndsWith("@odata.type", StringComparison.Ordinal);
}
