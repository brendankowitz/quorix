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
            return Task.FromResult(Append(action));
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

            return Task.FromResult(new SuccessorAppend(winner, Append(winner)));
        }
    }

    public Task<Page<StoredEnforcementAction>> ListAllAsync(int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read("enforcement-all", _db.Enforcement.Values.Select(r => r.Action).Select(a => (a.Id.ToString(), new StoredEnforcementAction(new NodeRef(NodeType.EnforcementAction, a.Id).ToString(), a))), limit, continuationToken));
        }
    }

    public async Task<Page<EnforcementAction>> ListAsync(NodeRef subject, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<RecordedEnforcementAction> page = await ListRecordedAsync(subject, limit, continuationToken, cancellationToken);
        return new Page<EnforcementAction>([.. page.Items.Select(r => r.Action)], page.ContinuationToken);
    }

    public Task<Page<RecordedEnforcementAction>> ListRecordedAsync(NodeRef subject, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read(
                $"enforcement:{subject}",
                _db.Enforcement.Values.Where(r => r.Action.Subject == subject).Select(r => (OrderKeys.ReverseTime(r.Action.Id), r)),
                limit,
                continuationToken));
        }
    }

    public Task<RecordedEnforcementAction?> GetRecordedAsync(NodeRef subject, QxId actionId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.Enforcement.TryGetValue(actionId, out RecordedEnforcementAction? stored) && stored.Action.Subject == subject ? stored : null);
        }
    }

    public Task<EnforcementAction?> GetSuccessorAsync(QxId actionId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.EnforcementSuccessors.GetValueOrDefault(actionId));
        }
    }

    // The caller holds the gate.
    private WriteOutcome Append(EnforcementAction action)
    {
        if (_db.Enforcement.TryGetValue(action.Id, out RecordedEnforcementAction? stored))
        {
            return Structural.Same(stored.Action, action) ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict;
        }

        _db.Enforcement[action.Id] = new RecordedEnforcementAction(action, _db.Clock.GetUtcNow());
        return WriteOutcome.Created;
    }
}
