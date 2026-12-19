// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Network;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="INetworkSanctionStore"/> in <c>NetworkSanctions</c>, one partition <c>s</c>: the append-only
/// log under <c>log:{id}</c>, the active set under <c>active:{id}</c>, and <c>lifted:{id}</c> naming
/// (<c>l</c>) the one lift that ended a sanction. A block or throttle adds its log and active rows in one
/// transaction; a lift adds its log row and the <c>lifted:</c> row and deletes the lifted active row in one
/// transaction, so the active set never disagrees with the log and a sanction is lifted at most once. Moderator actions are rare, so one partition is enough.
/// Properties: <c>n</c> CIDR (a slash is not allowed in a key), <c>a</c> action, <c>rc</c> reason code,
/// <c>rv</c> reviewer, <c>s</c>/<c>e</c> start and end ticks, <c>rl</c> rules version, <c>sp</c> superseded ID.
/// </summary>
public sealed class AzureNetworkSanctionStore(StorageTables tables) : INetworkSanctionStore
{
    private const string Partition = "s";
    private const string LogPrefix = "log:";
    private const string ActivePrefix = "active:";
    private const string LiftedPrefix = "lifted:";
    private const int MaxAttempts = 8;

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<WriteOutcome> AppendAsync(NetworkSanction sanction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sanction);
        TableClient table = _tables.NetworkSanctions;
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            if (await table.GetAsync(Partition, LogPrefix + sanction.Id, cancellationToken) is { } stored)
            {
                return Read(stored) == sanction ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict;
            }

            List<TableTransactionAction> actions = [new(TableTransactionActionType.Add, Write(LogPrefix, sanction))];
            if (sanction.Action != NetworkSanctionAction.Lift)
            {
                actions.Add(new TableTransactionAction(TableTransactionActionType.Add, Write(ActivePrefix, sanction)));
            }
            else if (sanction.Supersedes is { } lifted)
            {
                if (await table.GetAsync(Partition, LiftedPrefix + lifted, cancellationToken) is { } marker
                    && Values.Id(marker, "l") != sanction.Id)
                {
                    return WriteOutcome.Conflict;
                }

                actions.Add(new TableTransactionAction(TableTransactionActionType.Add, new TableEntity(Partition, LiftedPrefix + lifted) { ["l"] = sanction.Id.ToString() }));
                if (await table.GetAsync(Partition, ActivePrefix + lifted, cancellationToken) is { } active)
                {
                    actions.Add(new TableTransactionAction(TableTransactionActionType.Delete, active, active.ETag));
                }
            }

            try
            {
                await table.SubmitTransactionAsync(actions, cancellationToken);
                return WriteOutcome.Created;
            }
            catch (TableTransactionFailedException exception) when (exception.Status is 404 or 409 or 412)
            {
                // A concurrent append stored this ID, or the active row moved or expired. Re-read and decide again.
            }
        }

        throw new InvalidOperationException($"Network sanction {sanction.Id} is too contended; retry.");
    }

    public async Task<NetworkSanction?> GetAsync(QxId sanctionId, CancellationToken cancellationToken) =>
        await _tables.NetworkSanctions.GetAsync(Partition, LogPrefix + sanctionId, cancellationToken) is { } row ? Read(row) : null;

    public async Task<NetworkSanction?> GetLiftAsync(QxId liftedId, CancellationToken cancellationToken) =>
        await _tables.NetworkSanctions.GetAsync(Partition, LiftedPrefix + liftedId, cancellationToken) is { } marker
            ? await GetAsync(Values.Id(marker, "l"), cancellationToken)
            : null;

    public async Task<IReadOnlyList<NetworkSanction>> ListInForceAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        List<NetworkSanction> inForce = [];
        foreach (TableEntity row in await _tables.NetworkSanctions.QueryPrefixAsync(Partition, ActivePrefix, cancellationToken))
        {
            NetworkSanction sanction = Read(row);
            if (sanction.EndsAt <= now)
            {
                await _tables.NetworkSanctions.DeleteIfUnchangedAsync(row, cancellationToken);
            }
            else if (sanction.IsInForceAt(now))
            {
                inForce.Add(sanction);
            }
        }

        return inForce;
    }

    private static TableEntity Write(string prefix, NetworkSanction sanction) => new TableEntity(Partition, prefix + sanction.Id)
    {
        ["n"] = sanction.Network.ToString(),
        ["a"] = (int)sanction.Action,
        ["rc"] = sanction.ReasonCode,
        ["rv"] = sanction.ReviewerId.ToString(),
        ["s"] = Values.Ticks(sanction.StartsAt),
        ["e"] = Values.Ticks(sanction.EndsAt),
        ["rl"] = sanction.RulesVersion,
        ["sp"] = sanction.Supersedes?.ToString(),
    }.Pruned();

    private static NetworkSanction Read(TableEntity row)
    {
        string id = row.RowKey[(row.RowKey.IndexOf(':', StringComparison.Ordinal) + 1)..];
        return new NetworkSanction(
            QxId.TryParse(id, out QxId parsed) ? parsed : throw new InvalidDataException($"Row key {row.RowKey} does not end in an ID."),
            NetworkPrefix.TryParse(Values.String(row, "n"), out NetworkPrefix network) ? network : throw Values.Malformed(row, "n"),
            Values.Enum<NetworkSanctionAction>(row, "a"),
            Values.String(row, "rc"),
            Values.Id(row, "rv"),
            Values.Time(row, "s"),
            Values.Time(row, "e"),
            Values.String(row, "rl"),
            Values.OptionalId(row, "sp"));
    }
}
