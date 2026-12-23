// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.DataLayer.InMemory;
using Quorix.DataLayer.InMemory.Stores;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Fakes;

/// <summary>The in-memory hash keys, with a switch to fail every read.</summary>
internal sealed class FakeHashKeyStore(InMemoryDatabase database) : IHashKeyStore
{
    private readonly InMemoryHashKeyStore _inner = new(database);

    /// <summary>While set, every read throws this, as a damaged row or an unavailable table does.</summary>
    public Exception? Failure { get; set; }

    public Task<byte[]> GetOrAddAsync(HashKeyPurpose purpose, ReadOnlyMemory<byte> candidate, CancellationToken cancellationToken) =>
        Failure is { } failure ? throw failure : _inner.GetOrAddAsync(purpose, candidate, cancellationToken);
}
