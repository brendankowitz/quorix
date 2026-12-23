// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.DataLayer.Testing.Contracts;

namespace Quorix.DataLayer.AzureStorage.Tests.Contracts;

public sealed class AzureContentQuarantineStoreTests(AzuriteFixture fixture) : ContentQuarantineStoreContract(fixture);
