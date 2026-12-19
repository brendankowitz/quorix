// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Network;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Fakes;

internal sealed class FakeNetworkSanctionStore : INetworkSanctionStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<QxId, NetworkSanction> _log = [];
    private readonly HashSet<QxId> _active = [];
    private readonly Dictionary<QxId, QxId> _lifts = [];

    public IReadOnlyList<NetworkSanction> All { get { lock (_gate) { return [.. _log.Values]; } } }

    public Task<NetworkSanction?> GetLiftAsync(QxId liftedId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_lifts.TryGetValue(liftedId, out QxId lift) ? _log[lift] : null);
        }
    }

    public Task<WriteOutcome> AppendAsync(NetworkSanction sanction, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_log.TryGetValue(sanction.Id, out NetworkSanction? stored))
            {
                return Task.FromResult(stored == sanction ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict);
            }

            if (sanction.Action == NetworkSanctionAction.Lift && _lifts.ContainsKey(sanction.Supersedes!.Value))
            {
                return Task.FromResult(WriteOutcome.Conflict);
            }

            _log[sanction.Id] = sanction;
            if (sanction.Action == NetworkSanctionAction.Lift)
            {
                _active.Remove(sanction.Supersedes!.Value);
                _lifts[sanction.Supersedes!.Value] = sanction.Id;
            }
            else
            {
                _active.Add(sanction.Id);
            }

            return Task.FromResult(WriteOutcome.Created);
        }
    }

    public Task<NetworkSanction?> GetAsync(QxId sanctionId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_log.GetValueOrDefault(sanctionId));
        }
    }

    public Task<IReadOnlyList<NetworkSanction>> ListInForceAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<NetworkSanction>>([.. _active.Select(id => _log[id]).Where(s => s.IsInForceAt(now))]);
        }
    }
}
