// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.DataLayer.InMemory.Stores;
using Quorix.DataLayer.Testing.Contracts;

namespace Quorix.DataLayer.InMemory.Tests.Contracts;

public sealed class InMemoryMaintenanceStoreTests : MaintenanceStoreContract
{
    protected override Task<MaintenanceStores> OwnStorageAsync()
    {
        InMemoryDatabase db = new();
        return Task.FromResult(new MaintenanceStores(new InMemoryMaintenanceStore(db), new InMemoryTrackRecordStore(db), new InMemoryDirectionStore(db), new InMemoryLearningEvidenceStore(db)));
    }
}
