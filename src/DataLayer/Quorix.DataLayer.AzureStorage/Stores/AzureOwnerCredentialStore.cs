// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="IOwnerCredentialStore"/> in <c>OwnerCredentials</c>. An owner's partition (its ID) holds:
/// <c>account</c> with <c>n</c>, the passkey count; <c>pk:{credential hash}</c> per passkey (<c>d</c> sealed
/// credential, <c>n</c> signature counter, <c>c</c> created and <c>u</c> last-used ticks); <c>s:{token hash}</c>
/// per session (<c>k</c> the passkey's hash, <c>i</c> issued and <c>x</c> expiry ticks); and <c>email</c>
/// (<c>d</c> sealed address). A passkey row and <c>account</c> change together in one entity-group transaction
/// under If-Match. Credential ID hashes are indexed in <c>c-{first two hex}</c> partitions, one row each
/// (<c>o</c> the owner), inserted before the passkey and never changed or deleted: a credential ID belongs to the
/// first owner that offered it, so no later write can strand a stored passkey without its index row. An index row
/// whose passkey is not stored (an addition that lost a race, or a removed passkey) is harmless: it names nobody
/// until its owner stores that passkey (<see cref="FindPasskeyOwnerAsync"/> checks), and an authenticator never
/// issues the same credential ID to another account. <c>mark:{change}</c> rows (<c>t</c> ticks) hold
/// <see cref="OwnerChange"/> marks.
/// </summary>
public sealed class AzureOwnerCredentialStore(StorageTables tables) : IOwnerCredentialStore
{
    private const string AccountRow = "account";
    private const string EmailRow = "email";
    private const string PasskeyPrefix = "pk:";
    private const string SessionPrefix = "s:";
    private const string GenerationRow = "generation";
    private const int MaxAttempts = 64;

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    private TableClient Table => _tables.OwnerCredentials;

    public async Task<PasskeyAddition> TryAddFirstPasskeyAsync(OwnerPasskey passkey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(passkey);
        string partition = StorageKeys.ObjectPartition(passkey.OwnerId);
        if (await Table.GetAsync(partition, AccountRow, cancellationToken) is not null)
        {
            return PasskeyAddition.AlreadyHasPasskey;
        }

        if (!await IndexAsync(passkey, cancellationToken))
        {
            return PasskeyAddition.CredentialTaken;
        }

        List<TableTransactionAction> actions =
        [
            new(TableTransactionActionType.Add, Account(partition, 1)),
            new(TableTransactionActionType.Add, Row(passkey)),
        ];

        // Losing means another first passkey won. The index row stays either way: it may be the winner's.
        return await Table.TrySubmitAsync(actions, cancellationToken) ? PasskeyAddition.Added : PasskeyAddition.AlreadyHasPasskey;
    }

    public async Task<PasskeyAddition> TryAddPasskeyAsync(OwnerPasskey passkey, int maxPasskeys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(passkey);
        ArgumentOutOfRangeException.ThrowIfNegative(maxPasskeys);
        string partition = StorageKeys.ObjectPartition(passkey.OwnerId);
        for (int attempt = 1; ; attempt++)
        {
            if (await Table.GetAsync(partition, AccountRow, cancellationToken) is not { } account)
            {
                return PasskeyAddition.NoPasskeyYet;
            }

            // The limit is checked before the index row is written, so a refused addition leaves nothing behind.
            int held = Values.Int(account, "n");
            if (held >= maxPasskeys)
            {
                return await IndexedForAnotherAsync(passkey, cancellationToken) || await Table.GetAsync(partition, PasskeyRow(passkey.CredentialHash), cancellationToken) is not null
                    ? PasskeyAddition.CredentialTaken
                    : PasskeyAddition.LimitReached;
            }

            if (!await IndexAsync(passkey, cancellationToken)
                || await Table.GetAsync(partition, PasskeyRow(passkey.CredentialHash), cancellationToken) is not null)
            {
                return PasskeyAddition.CredentialTaken;
            }

            List<TableTransactionAction> actions =
            [
                new(TableTransactionActionType.UpdateReplace, Account(partition, held + 1), account.ETag),
                new(TableTransactionActionType.Add, Row(passkey)),
            ];
            if (await Table.TrySubmitAsync(actions, cancellationToken))
            {
                return PasskeyAddition.Added;
            }

            await BackOffAsync(attempt, cancellationToken);
        }
    }

    public async Task<int> CountPasskeysAsync(QxId ownerId, CancellationToken cancellationToken) =>
        await Table.GetAsync(StorageKeys.ObjectPartition(ownerId), AccountRow, cancellationToken) is { } account ? Values.Int(account, "n") : 0;

    public async Task<Versioned<OwnerPasskey>?> GetPasskeyAsync(QxId ownerId, ContentHash credentialHash, CancellationToken cancellationToken) =>
        await Table.GetAsync(StorageKeys.ObjectPartition(ownerId), PasskeyRow(credentialHash), cancellationToken) is { } row
            ? new Versioned<OwnerPasskey>(Read(ownerId, row), row.Token())
            : null;

    public async Task<QxId?> FindPasskeyOwnerAsync(ContentHash credentialHash, CancellationToken cancellationToken)
    {
        if (await Table.GetAsync(IndexPartition(credentialHash), credentialHash.Value, cancellationToken) is not { } index)
        {
            return null;
        }

        // The index is written before the passkey: it names an owner only once that owner holds the passkey.
        QxId owner = Values.Id(index, "o");
        return await Table.GetAsync(StorageKeys.ObjectPartition(owner), PasskeyRow(credentialHash), cancellationToken) is null ? null : owner;
    }

    public async Task<IReadOnlyList<OwnerPasskey>> ListPasskeysAsync(QxId ownerId, CancellationToken cancellationToken) =>
        [.. (await Table.QueryPrefixAsync(StorageKeys.ObjectPartition(ownerId), PasskeyPrefix, cancellationToken))
            .Select(row => Read(ownerId, row))
            .OrderBy(p => p.CreatedAt)
            .ThenBy(p => p.CredentialHash.Value, StringComparer.Ordinal)];

    public Task<ConditionalWriteResult> UpdatePasskeyAsync(OwnerPasskey passkey, VersionToken expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(passkey);
        return Table.TryReplaceAsync(Row(passkey), expected, cancellationToken);
    }

    public async Task<PasskeyRemoval> RemovePasskeyAsync(QxId ownerId, ContentHash credentialHash, CancellationToken cancellationToken)
    {
        string partition = StorageKeys.ObjectPartition(ownerId);
        for (int attempt = 1; ; attempt++)
        {
            if (await Table.GetAsync(partition, PasskeyRow(credentialHash), cancellationToken) is not { } row)
            {
                return PasskeyRemoval.NotFound;
            }

            TableEntity account = await Table.GetAsync(partition, AccountRow, cancellationToken)
                ?? throw new InvalidDataException($"Owner {ownerId} has a passkey row but no account row.");
            int held = Values.Int(account, "n");
            if (held <= 1)
            {
                return PasskeyRemoval.LastPasskey;
            }

            List<TableTransactionAction> actions =
            [
                new(TableTransactionActionType.UpdateReplace, Account(partition, held - 1), account.ETag),
                new(TableTransactionActionType.Delete, row, row.ETag),
            ];
            if (await Table.TrySubmitAsync(actions, cancellationToken))
            {
                return PasskeyRemoval.Removed;
            }

            await BackOffAsync(attempt, cancellationToken);
        }
    }

    public async Task AddSessionAsync(OwnerSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        TableEntity row = new(StorageKeys.ObjectPartition(session.OwnerId), SessionPrefix + session.TokenHash.Value)
        {
            ["k"] = session.CredentialHash.Value,
            ["i"] = Values.Ticks(session.IssuedAt),
            ["x"] = Values.Ticks(session.ExpiresAt),
            ["g"] = session.PasskeyRegistration.ToString("N"),
            ["e"] = session.Generation.ToString("N"),
        };
        if (await Table.TryAddAsync(row, cancellationToken) is null)
        {
            throw new InvalidOperationException("A fresh owner session collided with a stored one; the random source is broken.");
        }
    }

    public async Task<OwnerSession?> GetSessionAsync(QxId ownerId, ContentHash tokenHash, CancellationToken cancellationToken) =>
        await Table.GetAsync(StorageKeys.ObjectPartition(ownerId), SessionPrefix + tokenHash.Value, cancellationToken) is { } row
            ? ReadSession(ownerId, row)
            : null;

    public async Task<IReadOnlyList<OwnerSession>> ListSessionsAsync(QxId ownerId, CancellationToken cancellationToken) =>
        [.. (await Table.QueryPrefixAsync(StorageKeys.ObjectPartition(ownerId), SessionPrefix, cancellationToken)).Select(row => ReadSession(ownerId, row))];

    public Task RemoveSessionAsync(QxId ownerId, ContentHash tokenHash, CancellationToken cancellationToken) =>
        Table.DeleteIfExistsAsync(StorageKeys.ObjectPartition(ownerId), SessionPrefix + tokenHash.Value, cancellationToken);

    public async Task SetEmailAsync(QxId ownerId, string? sealedEmail, CancellationToken cancellationToken)
    {
        string partition = StorageKeys.ObjectPartition(ownerId);
        if (sealedEmail is null)
        {
            await Table.DeleteIfExistsAsync(partition, EmailRow, cancellationToken);
        }
        else
        {
            await Table.UpsertEntityAsync(new TableEntity(partition, EmailRow) { ["d"] = sealedEmail }, TableUpdateMode.Replace, cancellationToken);
        }
    }

    public async Task<string?> GetEmailAsync(QxId ownerId, CancellationToken cancellationToken) =>
        await Table.GetAsync(StorageKeys.ObjectPartition(ownerId), EmailRow, cancellationToken) is { } row ? Values.String(row, "d") : null;

    private static string PasskeyRow(ContentHash credentialHash) => PasskeyPrefix + credentialHash.Value;

    // A SHA-256 prefix: 256 partitions that fill evenly and never rise with time.
    private static string IndexPartition(ContentHash credentialHash) => $"c-{credentialHash.Value[..2]}";

    private static TableEntity Account(string partition, int held) => new(partition, AccountRow) { ["n"] = held };

    private static TableEntity Row(OwnerPasskey passkey) => new(StorageKeys.ObjectPartition(passkey.OwnerId), PasskeyRow(passkey.CredentialHash))
    {
        ["d"] = passkey.SealedCredential,
        ["n"] = (long)passkey.SignCount,
        ["c"] = Values.Ticks(passkey.CreatedAt),
        ["u"] = Values.Ticks(passkey.LastUsedAt),
        ["g"] = passkey.Registration.ToString("N"),
    };

    private static OwnerPasskey Read(QxId ownerId, TableEntity row) => new(
        ownerId,
        Hash(row.RowKey, PasskeyPrefix),
        Values.String(row, "d"),
        checked((uint)Values.Long(row, "n")),
        Values.Time(row, "c"),
        Values.Time(row, "u"),
        Registration(row));

    private static OwnerSession ReadSession(QxId ownerId, TableEntity row) =>
        new(ownerId, Hash(row.RowKey, SessionPrefix), Values.Hash(row, "k"), Values.Time(row, "i"), Values.Time(row, "x"), Registration(row), Value(row, "e"));

    private static Guid Registration(TableEntity row) => Value(row, "g");

    private static Guid Value(TableEntity row, string column) =>
        Guid.TryParseExact(Values.String(row, column), "N", out Guid value) ? value : throw new InvalidDataException($"Row {row.RowKey} has no value in {column}.");

    private static ContentHash Hash(string rowKey, string prefix) =>
        ContentHash.TryParse(rowKey[prefix.Length..], out ContentHash hash) ? hash : throw new InvalidDataException($"Row key {rowKey} does not end in a hash.");

    /// <summary>Claims the credential ID for the passkey's owner, insert-if-absent. False when another owner holds it.</summary>
    private async Task<bool> IndexAsync(OwnerPasskey passkey, CancellationToken cancellationToken) =>
        await Table.TryAddAsync(new TableEntity(IndexPartition(passkey.CredentialHash), passkey.CredentialHash.Value) { ["o"] = passkey.OwnerId.ToString() }, cancellationToken) is not null
        || !await IndexedForAnotherAsync(passkey, cancellationToken);

    private async Task<bool> IndexedForAnotherAsync(OwnerPasskey passkey, CancellationToken cancellationToken) =>
        await Table.GetAsync(IndexPartition(passkey.CredentialHash), passkey.CredentialHash.Value, cancellationToken) is { } index
        && Values.Id(index, "o") != passkey.OwnerId;

    public async Task<Guid> GetSessionGenerationAsync(QxId ownerId, CancellationToken cancellationToken) =>
        await Table.GetAsync(StorageKeys.ObjectPartition(ownerId), GenerationRow, cancellationToken) is { } row ? Value(row, "g") : Guid.Empty;

    public Task AdvanceSessionGenerationAsync(QxId ownerId, Guid value, CancellationToken cancellationToken) =>
        Table.UpsertEntityAsync(new TableEntity(StorageKeys.ObjectPartition(ownerId), GenerationRow) { ["g"] = value.ToString("N") }, TableUpdateMode.Replace, cancellationToken);

    public Task MarkChangeAsync(QxId ownerId, OwnerChange change, DateTimeOffset at, CancellationToken cancellationToken) =>
        Table.UpsertEntityAsync(new TableEntity(StorageKeys.ObjectPartition(ownerId), MarkRow(change)) { ["t"] = Values.Ticks(at) }, TableUpdateMode.Replace, cancellationToken);

    public async Task<DateTimeOffset?> GetChangeAsync(QxId ownerId, OwnerChange change, CancellationToken cancellationToken) =>
        await Table.GetAsync(StorageKeys.ObjectPartition(ownerId), MarkRow(change), cancellationToken) is { } row ? Values.Time(row, "t") : null;

    private static string MarkRow(OwnerChange change) => change switch
    {
        OwnerChange.OperatorClaim => "mark:operator-claim",
        OwnerChange.Takeover => "mark:takeover",
        _ => throw new ArgumentOutOfRangeException(nameof(change), change, "Unknown owner change."),
    };

    private static async Task BackOffAsync(int attempt, CancellationToken cancellationToken)
    {
        if (attempt >= MaxAttempts)
        {
            throw new InvalidOperationException($"An owner's passkeys could not be changed after {MaxAttempts} attempts.");
        }

        // A little longer each round so a crowd of writers spreads out.
        await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(attempt, 20)), cancellationToken);
    }
}
