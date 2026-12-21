// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.DataLayer.InMemory.Stores;
using Quorix.DataLayer.Testing.Contracts;

namespace Quorix.DataLayer.InMemory.Tests.Contracts;

public sealed class InMemoryHashKeyStoreTests() : HashKeyStoreContract(new InMemoryStorageFactory())
{
    protected override Task<IsolatedHashKeys> CreateIsolatedAsync()
    {
        InMemoryDatabase database = new();
        return Task.FromResult(new IsolatedHashKeys(() => new InMemoryHashKeyStore(database)));
    }
}
