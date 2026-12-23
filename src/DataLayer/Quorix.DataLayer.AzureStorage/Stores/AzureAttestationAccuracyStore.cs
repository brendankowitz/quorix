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
/// scored attestation and the total <c>t</c>, changed together, conditional on both as read. When the total was lost, does
/// not read, or cannot hold the contribution stored for the claim, the same transaction stores one added up again from the
/// contributions, or throws <see cref="InvalidDataException"/> when one of another claim does not read. The rebuild needs
/// that too: it applies the scores to a table it cleared, where a score applied while it was being cleared can be left
/// without its total.
/// </summary>
public sealed class AzureAttestationAccuracyStore(StorageTables tables) : IAttestationAccuracyStore
{
    private const int MaxAttempts = 8;
    private const int MaxBackOffMilliseconds = 100;
    private const string TotalRow = "t";
    private const string ContributionPrefix = "c:";

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<AggregateWrite> ApplyAsync(QxId agentId, QxId claimId, bool right, CancellationToken cancellationToken)
    {
        string partition = Partition(agentId);
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            TableEntity? total = await _tables.Aggregates.GetAsync(partition, TotalRow, cancellationToken);
            TableEntity? stored = await _tables.Aggregates.GetAsync(partition, ContributionPrefix + claimId, cancellationToken);
            bool? before = IsRight(stored);
            bool readable = Values.TryRead(total, ToAccuracy, out AttestationAccuracy? sum);
            // The stored score is one of those right, or one of the others.
            bool damaged = !readable || (stored is not null && before is null) || sum!.Right < (before == true ? 1 : 0) || sum.Scored - sum.Right < (before == false ? 1 : 0);
            if (damaged)
            {
                // Every contribution is written with the total, so the write below fails if one lands after the total was read.
                List<TableEntity> scored = await _tables.Aggregates.QueryPrefixAsync(partition, ContributionPrefix, cancellationToken);
                if (scored.Find(r => IsRight(r) is null && r.RowKey != ContributionPrefix + claimId) is { } unreadable)
                {
                    // A total without it would read as whole, and nothing would add it later.
                    throw new InvalidDataException($"Attestation score {partition}/{unreadable.RowKey} does not read, so the agent's total cannot be added up; run aggregates-rebuild.");
                }

                sum = new AttestationAccuracy(scored.Count(r => IsRight(r) is not null), scored.Count(r => IsRight(r) == true));
            }

            if (before == right && !damaged)
            {
                return AggregateWrite.Unchanged;
            }

            AttestationAccuracy updated = new(sum!.Scored + (before is null ? 1 : 0), sum.Right + (right ? 1 : 0) - (before == true ? 1 : 0));
            if (await _tables.Aggregates.TrySubmitAsync(
                [
                    Save(new TableEntity(partition, ContributionPrefix + claimId) { ["r"] = right }, stored),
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
        await _tables.Aggregates.GetAsync(Partition(agentId), TotalRow, cancellationToken) is { } total ? ToAccuracy(total) : AttestationAccuracy.None;

    private static string Partition(QxId agentId) => $"aa:{agentId}";

    private static AttestationAccuracy ToAccuracy(TableEntity row) => new(Values.Count(row, "s"), Values.Count(row, "r"));

    // Null for a contribution that is absent or does not read.
    private static bool? IsRight(TableEntity? contribution) => contribution?["r"] as bool?;

    private static TableTransactionAction Save(TableEntity updated, TableEntity? read) =>
        read is null
            ? new TableTransactionAction(TableTransactionActionType.Add, updated)
            : new TableTransactionAction(TableTransactionActionType.UpdateReplace, updated, read.ETag);
}
