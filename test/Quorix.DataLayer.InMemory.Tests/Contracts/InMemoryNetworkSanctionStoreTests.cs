// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.DataLayer.Testing.Contracts;

namespace Quorix.DataLayer.InMemory.Tests.Contracts;

public sealed class InMemoryNetworkSanctionStoreTests() : NetworkSanctionStoreContract(new InMemoryStorageFactory());
