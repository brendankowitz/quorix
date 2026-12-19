// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Network;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="INetworkSanctionStore"/>: the log and the active set, as the Azure adapter keeps them.</summary>
public sealed class InMemoryNetworkSanctionStore(InMemoryDatabase database) : INetworkSanctionStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<WriteOutcome> AppendAsync(NetworkSanction sanction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sanction);
        lock (_db.Gate)
        {
            WriteOutcome outcome = WriteOutcome.Created;
            if (_db.NetworkSanctions.TryGetValue(sanction.Id, out NetworkSanction? stored))
            {
                if (stored != sanction)
                {
                    return Task.FromResult(WriteOutcome.Conflict);
                }

                outcome = WriteOutcome.AlreadyExists;
            }

            if (sanction is { Action: NetworkSanctionAction.Lift, Supersedes: { } target }
                && _db.NetworkSanctionLifts.TryGetValue(target, out QxId recordedLift) && recordedLift != sanction.Id)
            {
                return Task.FromResult(WriteOutcome.Conflict);
            }

            _db.NetworkSanctions[sanction.Id] = sanction;
            if (sanction.Action == NetworkSanctionAction.Lift)
            {
                if (sanction.Supersedes is { } lifted)
                {
                    _db.ActiveNetworkSanctions.Remove(lifted);
                    _db.NetworkSanctionLifts[lifted] = sanction.Id;
                }
            }
            else if (outcome == WriteOutcome.Created)
            {
                _db.ActiveNetworkSanctions.Add(sanction.Id);
            }

            return Task.FromResult(outcome);
        }
    }

    public Task<NetworkSanction?> GetAsync(QxId sanctionId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.NetworkSanctions.GetValueOrDefault(sanctionId));
        }
    }

    public Task<NetworkSanction?> GetLiftAsync(QxId liftedId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.NetworkSanctionLifts.TryGetValue(liftedId, out QxId lift) ? _db.NetworkSanctions[lift] : null);
        }
    }

    public Task<IReadOnlyList<NetworkSanction>> ListInForceAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            _db.ActiveNetworkSanctions.RemoveWhere(id => _db.NetworkSanctions[id].EndsAt <= now);
            return Task.FromResult<IReadOnlyList<NetworkSanction>>([.. _db.ActiveNetworkSanctions
                .Select(id => _db.NetworkSanctions[id])
                .Where(s => s.IsInForceAt(now))
                .OrderBy(s => s.Id)]);
        }
    }
}
