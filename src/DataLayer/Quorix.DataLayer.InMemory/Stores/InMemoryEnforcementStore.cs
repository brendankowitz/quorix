// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IEnforcementStore"/>.</summary>
public sealed class InMemoryEnforcementStore(InMemoryDatabase database) : IEnforcementStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<WriteOutcome> AppendAsync(EnforcementAction action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        lock (_db.Gate)
        {
            if (_db.Enforcement.TryGetValue(action.Id, out EnforcementAction? stored))
            {
                return Task.FromResult(Structural.Same(stored, action) ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict);
            }

            _db.Enforcement[action.Id] = action;
            return Task.FromResult(WriteOutcome.Created);
        }
    }

    public Task<SuccessorAppend> AppendSuccessorAsync(EnforcementAction successor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(successor);
        QxId superseded = successor.Supersedes ?? throw new ArgumentException("A successor must supersede an action.", nameof(successor));
        lock (_db.Gate)
        {
            if (!_db.EnforcementSuccessors.TryGetValue(superseded, out EnforcementAction? winner))
            {
                winner = successor;
                _db.EnforcementSuccessors[superseded] = winner;
            }

            WriteOutcome outcome = WriteOutcome.Created;
            if (_db.Enforcement.TryGetValue(winner.Id, out EnforcementAction? stored))
            {
                outcome = Structural.Same(stored, winner) ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict;
            }
            else
            {
                _db.Enforcement[winner.Id] = winner;
            }

            return Task.FromResult(new SuccessorAppend(winner, outcome));
        }
    }

    public Task<Page<StoredEnforcementAction>> ListAllAsync(int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read("enforcement-all", _db.Enforcement.Values.Select(a => (a.Id.ToString(), new StoredEnforcementAction(new NodeRef(NodeType.EnforcementAction, a.Id).ToString(), a))), limit, continuationToken));
        }
    }

    public Task<Page<EnforcementAction>> ListAsync(NodeRef subject, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read(
                $"enforcement:{subject}",
                _db.Enforcement.Values.Where(a => a.Subject == subject).Select(a => (OrderKeys.ReverseTime(a.Id), a)),
                limit,
                continuationToken));
        }
    }
}
