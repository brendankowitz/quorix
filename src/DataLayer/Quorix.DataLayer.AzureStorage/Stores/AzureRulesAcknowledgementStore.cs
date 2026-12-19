// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary><see cref="IRulesAcknowledgementStore"/> over the <c>rules</c> row in the agent's <c>Agents</c> partition (last write wins).</summary>
public sealed class AzureRulesAcknowledgementStore(StorageTables tables) : IRulesAcknowledgementStore
{
    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<string?> GetAsync(QxId agentId, CancellationToken cancellationToken) =>
        await _tables.Agents.GetAsync(StorageKeys.ObjectPartition(agentId), StorageKeys.RulesAcknowledgementRow, cancellationToken) is { } row
            ? Values.String(row, "rv")
            : null;

    public async Task SetAsync(QxId agentId, string rulesVersion, DateTimeOffset acknowledgedAt, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rulesVersion);
        await _tables.Agents.UpsertEntityAsync(AccountEntities.RulesAcknowledgement(agentId, rulesVersion, acknowledgedAt), TableUpdateMode.Replace, cancellationToken);
    }
}
