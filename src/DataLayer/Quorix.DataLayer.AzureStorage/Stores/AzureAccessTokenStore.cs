// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="IAccessTokenStore"/> in <c>AccessTokens</c>: partition the agent ID, row the SHA-256 of the
/// token (64 hex). Properties: <c>k</c> key thumbprint, <c>n</c> key incarnation (absent on rows from before incarnations, read as empty), <c>s</c> scope flags, <c>i</c> issued and <c>x</c>
/// expiry ticks, <c>a</c> audience (absent on rows from before audiences, read as null). The token itself is never stored. One more row per agent, <see cref="LedgerRow"/>, lists
/// the expiry ticks of the agent's tokens (<c>e</c>, space-separated): an insert prunes it, checks the
/// count, and writes it with the token row in one entity-group transaction under If-Match, so concurrent
/// issuers serialise on it and never exceed the cap. An agent without a ledger is seeded from its rows.
/// </summary>
public sealed class AzureAccessTokenStore(StorageTables tables) : IAccessTokenStore
{
    /// <summary>The ledger's row key; token rows are 64 hex digits, so it cannot collide with one.</summary>
    public const string LedgerRow = "ledger";

    private const int MaxAttempts = 64;
    private const int StatusNotFound = 404;
    private const int StatusConflict = 409;
    private const int StatusPreconditionFailed = 412;

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<bool> TryAddAsync(AccessTokenRecord token, int maxLive, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentOutOfRangeException.ThrowIfNegative(maxLive);
        string partition = StorageKeys.ObjectPartition(token.AgentId);
        TableEntity row = new(partition, token.TokenHash.Value)
        {
            ["k"] = token.KeyThumbprint,
            ["n"] = token.KeyIncarnation,
            ["s"] = (int)token.Scopes,
            ["i"] = Values.Ticks(token.IssuedAt),
            ["x"] = Values.Ticks(token.ExpiresAt),
        };
        if (token.Audience is not null)
        {
            row["a"] = token.Audience;
        }

        for (int attempt = 1; ; attempt++)
        {
            TableEntity? ledger = await _tables.AccessTokens.GetAsync(partition, LedgerRow, cancellationToken);
            List<long> live = [.. (ledger is null ? await ScanExpiriesAsync(partition, cancellationToken) : ReadLedger(ledger)).Where(x => x > Values.Ticks(now))];
            if (live.Count >= maxLive)
            {
                return false;
            }

            live.Add(Values.Ticks(token.ExpiresAt));
            TableEntity updated = new(partition, LedgerRow) { ["e"] = string.Join(' ', live.Select(x => x.ToString(CultureInfo.InvariantCulture))) };
            List<TableTransactionAction> actions =
            [
                ledger is null ? new(TableTransactionActionType.Add, updated) : new(TableTransactionActionType.UpdateReplace, updated, ledger.ETag),
                new(TableTransactionActionType.Add, row),
            ];
            try
            {
                await _tables.AccessTokens.SubmitTransactionAsync(actions, cancellationToken);
                return true;
            }
            catch (TableTransactionFailedException exception) when (exception.FailedTransactionActionIndex == 1 && exception.Status == StatusConflict)
            {
                throw new InvalidOperationException("A fresh access token collided with a stored one; the random source is broken.", exception);
            }
            catch (TableTransactionFailedException exception) when (
                exception.Status is StatusConflict or StatusPreconditionFailed && attempt < MaxAttempts)
            {
                // Another issuer moved the ledger first: re-read it and decide again.
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(attempt, 20)), cancellationToken);
            }
        }
    }

    public async Task<AccessTokenRecord?> GetAsync(QxId agentId, ContentHash tokenHash, CancellationToken cancellationToken) =>
        await _tables.AccessTokens.GetAsync(StorageKeys.ObjectPartition(agentId), tokenHash.Value, cancellationToken) is { } row
            ? Read(agentId, row)
            : null;

    public async Task<int> PurgeExpiredAsync(QxId agentId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        int live = 0;
        string partition = StorageKeys.ObjectPartition(agentId);
        await foreach (TableEntity row in _tables.AccessTokens.QueryAsync<TableEntity>(
            TableClient.CreateQueryFilter($"PartitionKey eq {partition} and RowKey ne {LedgerRow}"), select: ["PartitionKey", "RowKey", "x"], cancellationToken: cancellationToken))
        {
            if (Values.Time(row, "x") <= now)
            {
                await _tables.AccessTokens.DeleteIfUnchangedAsync(row, cancellationToken);
            }
            else
            {
                live++;
            }
        }

        return live;
    }

    public async Task<bool> TryRemoveAsync(QxId agentId, ContentHash tokenHash, CancellationToken cancellationToken)
    {
        string partition = StorageKeys.ObjectPartition(agentId);
        for (int attempt = 1; ; attempt++)
        {
            TableEntity? row = await _tables.AccessTokens.GetAsync(partition, tokenHash.Value, cancellationToken);
            if (row is null)
            {
                return false;
            }

            // The ledger lists expiries, not tokens: one entry with this token's expiry goes (another token
            // with the same expiry is counted the same). An agent without a ledger (its tokens predate it) gets
            // one here, seeded from its other rows in the same transaction as the delete: an issuer seeding it
            // at the same time from a scan that still saw this row conflicts with this Add, and one of the two
            // retries against the ledger the other wrote, so the revoked token is never counted.
            TableEntity? ledger = await _tables.AccessTokens.GetAsync(partition, LedgerRow, cancellationToken);
            List<long> expiries = ledger is null
                ? await ScanExpiriesAsync(partition, cancellationToken)
                : [.. ReadLedger(ledger)];
            expiries.Remove(Values.Long(row, "x"));
            TableEntity updated = new(partition, LedgerRow) { ["e"] = string.Join(' ', expiries.Select(x => x.ToString(CultureInfo.InvariantCulture))) };
            List<TableTransactionAction> actions =
            [
                ledger is null ? new(TableTransactionActionType.Add, updated) : new(TableTransactionActionType.UpdateReplace, updated, ledger.ETag),
                new(TableTransactionActionType.Delete, row, row.ETag),
            ];

            try
            {
                await _tables.AccessTokens.SubmitTransactionAsync(actions, cancellationToken);
                return true;
            }
            catch (TableTransactionFailedException exception) when (
                exception.Status is StatusNotFound or StatusConflict or StatusPreconditionFailed && attempt < MaxAttempts)
            {
                // The ledger moved, the ledger appeared, or the row went meanwhile: read both again.
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(attempt, 20)), cancellationToken);
            }
        }
    }

    private static IEnumerable<long> ReadLedger(TableEntity ledger) =>
        Values.String(ledger, "e").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => long.Parse(x, CultureInfo.InvariantCulture));

    // An agent with no ledger yet (its tokens predate it): count the token rows themselves.
    private async Task<List<long>> ScanExpiriesAsync(string partition, CancellationToken cancellationToken)
    {
        List<long> expiries = [];
        await foreach (TableEntity row in _tables.AccessTokens.QueryAsync<TableEntity>(
            TableClient.CreateQueryFilter($"PartitionKey eq {partition} and RowKey ne {LedgerRow}"), select: ["x"], cancellationToken: cancellationToken))
        {
            expiries.Add(Values.Long(row, "x"));
        }

        return expiries;
    }

    private static AccessTokenRecord Read(QxId agentId, TableEntity row) => new(
        agentId,
        ContentHash.TryParse(row.RowKey, out ContentHash hash) ? hash : throw new InvalidDataException($"Row key {row.RowKey} is not a token hash."),
        Values.String(row, "k"),
        row.GetGuid("n") ?? Guid.Empty,
        (AccessScopes)Values.Int(row, "s"),
        Values.Time(row, "i"),
        Values.Time(row, "x"),
        row.GetString("a"));
}
