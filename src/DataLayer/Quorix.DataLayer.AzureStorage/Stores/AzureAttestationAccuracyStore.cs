// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="IAttestationAccuracyStore"/> over <c>Aggregates</c>, partition <c>aa:{agent}</c>: a <c>c:{claim}</c> row per
/// scored attestation and the total <c>t</c>, changed together, conditional on both as read.
/// </summary>
public sealed class AzureAttestationAccuracyStore(StorageTables tables) : IAttestationAccuracyStore
{
    private const int MaxAttempts = 8;
    private const int MaxBackOffMilliseconds = 100;
    private const string TotalRow = "t";

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<AggregateWrite> ApplyAsync(QxId agentId, QxId claimId, bool right, CancellationToken cancellationToken)
    {
        string partition = Partition(agentId);
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            TableEntity? total = await _tables.Aggregates.GetAsync(partition, TotalRow, cancellationToken);
            TableEntity? stored = await _tables.Aggregates.GetAsync(partition, $"c:{claimId}", cancellationToken);
            bool? before = stored is null ? null : Values.Bool(stored, "r");
            if (before == right)
            {
                return AggregateWrite.Unchanged;
            }

            AttestationAccuracy sum = ToAccuracy(total);
            AttestationAccuracy updated = new(sum.Scored + (before is null ? 1 : 0), sum.Right + (right ? 1 : 0) - (before == true ? 1 : 0));
            if (await _tables.Aggregates.TrySubmitAsync(
                [
                    Save(new TableEntity(partition, $"c:{claimId}") { ["r"] = right }, stored),
                    Save(new TableEntity(partition, TotalRow) { ["s"] = updated.Scored, ["r"] = updated.Right }, total),
                ],
                cancellationToken))
            {
                return AggregateWrite.Applied;
            }

            if (attempt < MaxAttempts)
            {
                // Jittered and growing, as for the track records: retried at once, the writers of one agent's total keep losing to each other.
                await Task.Delay(Random.Shared.Next(1, Math.Min(MaxBackOffMilliseconds, 5 << attempt)), cancellationToken);
            }
        }

        throw new InvalidOperationException($"The attestation accuracy of agent {agentId} kept changing; the score is applied again by the next walk or rebuild.");
    }

    public async Task<AttestationAccuracy> GetAsync(QxId agentId, CancellationToken cancellationToken) =>
        ToAccuracy(await _tables.Aggregates.GetAsync(Partition(agentId), TotalRow, cancellationToken));

    private static string Partition(QxId agentId) => $"aa:{agentId}";

    private static AttestationAccuracy ToAccuracy(TableEntity? row) =>
        row is null ? AttestationAccuracy.None : new AttestationAccuracy(Values.Int(row, "s"), Values.Int(row, "r"));

    private static TableTransactionAction Save(TableEntity updated, TableEntity? read) =>
        read is null
            ? new TableTransactionAction(TableTransactionActionType.Add, updated)
            : new TableTransactionAction(TableTransactionActionType.UpdateReplace, updated, read.ETag);
}
