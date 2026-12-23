// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="IHashKeyStore"/> in the <c>HashKeys</c> table: partition <c>key</c>, row the purpose's number, the key in
/// <c>k</c> (binary). Added insert-if-absent; a caller that loses the race reads the winner's row. The partition is one
/// row per purpose and read once per process, so it never gets busy.
/// </summary>
public sealed class AzureHashKeyStore(StorageTables tables) : IHashKeyStore
{
    private const string Partition = "key";
    private const string KeyColumn = "k";

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<byte[]> GetOrAddAsync(HashKeyPurpose purpose, ReadOnlyMemory<byte> candidate, CancellationToken cancellationToken)
    {
        if (candidate.Length != IHashKeyStore.KeyLength)
        {
            throw new ArgumentException($"A hash key is {IHashKeyStore.KeyLength} bytes.", nameof(candidate));
        }

        TableClient table = _tables.HashKeys;
        string row = ((int)purpose).ToString(CultureInfo.InvariantCulture);
        if (await table.GetAsync(Partition, row, cancellationToken) is { } stored)
        {
            return KeyOf(stored);
        }

        TableEntity entity = new(Partition, row) { [KeyColumn] = candidate.ToArray() };
        if (await table.TryAddAsync(entity, cancellationToken) is not null)
        {
            return candidate.ToArray();
        }

        // Another caller added it first; the application never deletes a key, so the row is there to read.
        return KeyOf(await table.GetAsync(Partition, row, cancellationToken)
            ?? throw new InvalidDataException($"Hash key {row} was added by another caller and then removed."));
    }

    // Read untyped: GetBinary throws an invalid operation for a value of another type, which is damage like any other.
    private static byte[] KeyOf(TableEntity row) =>
        row.TryGetValue(KeyColumn, out object? value) && value is byte[] { Length: IHashKeyStore.KeyLength } key
            ? key
            : throw new InvalidDataException($"Hash key {row.RowKey} is not {IHashKeyStore.KeyLength} bytes.");
}
