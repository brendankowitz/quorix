// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.DataLayer.Testing;

/// <summary>Base of every contract suite: a fresh harness per test from the implementation's factory.</summary>
public abstract class StorageContract(IStorageFactory factory) : IAsyncLifetime
{
    private StorageHarness? _storage;

    protected StorageHarness Storage => _storage ?? throw new InvalidOperationException("The harness is created in InitializeAsync.");

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _storage = await factory.CreateAsync();

    public async ValueTask DisposeAsync()
    {
        if (_storage is not null)
        {
            await _storage.DisposeAsync();
        }

        GC.SuppressFinalize(this);
    }
}
