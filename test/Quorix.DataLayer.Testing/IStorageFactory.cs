// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.DataLayer.Testing;

/// <summary>Creates a <see cref="StorageHarness"/> for one test.</summary>
public interface IStorageFactory
{
    ValueTask<StorageHarness> CreateAsync();
}
