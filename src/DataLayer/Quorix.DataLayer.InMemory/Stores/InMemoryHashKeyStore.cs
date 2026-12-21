// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IHashKeyStore"/>: the first key added for a purpose stays.</summary>
public sealed class InMemoryHashKeyStore(InMemoryDatabase database) : IHashKeyStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<byte[]> GetOrAddAsync(HashKeyPurpose purpose, ReadOnlyMemory<byte> candidate, CancellationToken cancellationToken)
    {
        if (candidate.Length != IHashKeyStore.KeyLength)
        {
            throw new ArgumentException($"A hash key is {IHashKeyStore.KeyLength} bytes.", nameof(candidate));
        }

        lock (_db.Gate)
        {
            if (!_db.HashKeys.TryGetValue(purpose, out byte[]? key))
            {
                key = candidate.ToArray();
                _db.HashKeys.Add(purpose, key);
            }

            return Task.FromResult(key.ToArray());
        }
    }
}
