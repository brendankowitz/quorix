// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Fakes;

internal sealed class FakeEnforcementStore : IEnforcementStore
{
    private readonly Lock _gate = new();
    private readonly List<EnforcementAction> _actions = [];
    private readonly Dictionary<QxId, EnforcementAction> _successors = [];
    private readonly Dictionary<QxId, DateTimeOffset> _recordedAt = [];

    /// <summary>Dates each action when it is first recorded.</summary>
    public TimeProvider Clock { get; set; } = TimeProvider.System;

    /// <summary>Says that a recorded action was first recorded at another time.</summary>
    public void DateRecord(QxId actionId, DateTimeOffset at)
    {
        lock (_gate)
        {
            _recordedAt[actionId] = at;
        }
    }

    public IReadOnlyList<EnforcementAction> All { get { lock (_gate) { return [.. _actions]; } } }

    /// <summary>How many listing reads named each subject.</summary>
    public Dictionary<NodeRef, int> Lists { get; } = [];

    /// <summary>The actions read one at a time, in order.</summary>
    public List<QxId> Gets { get; } = [];

    /// <summary>When set, the next read of one action throws this.</summary>
    public Exception? FailNextGet { get; set; }

    /// <summary>An action whose history row does not read: neither alone nor with the rest of its history.</summary>
    public QxId? DamagedRecord { get; set; }

    /// <summary>An action whose history row, kept under its own subject, names <see cref="ForeignSubject"/> instead.</summary>
    public QxId? ForeignRecord { get; set; }

    /// <summary>The subject that <see cref="ForeignRecord"/> names.</summary>
    public NodeRef ForeignSubject { get; set; }

    public void Clear()
    {
        lock (_gate)
        {
            _actions.Clear();
            _successors.Clear();
        }
    }

    /// <summary>Runs once before the next append is written, as another decision landing first.</summary>
    public Func<Task>? BeforeNextAppend { get; set; }

    /// <summary>Leaves appeals and decisions out of a subject's history, as if they had never been recorded.</summary>
    public bool HideSuccessors { get; set; }

    /// <summary>When set, the next listing read throws this instead of returning a page.</summary>
    public Exception? FailNextList { get; set; }

    /// <summary>Runs once just before the next read of one subject's history, as a change between two reads of a standing.</summary>
    public (NodeRef Subject, Func<Task> Run)? BeforeNextListOf { get; set; }

    /// <summary>When set, every read of this subject's history fails as an unreachable store would.</summary>
    public NodeRef? FailListOf { get; set; }

    /// <summary>While set, this subject's history does not read, as a malformed row would make it; clearing it is the repair.</summary>
    public NodeRef? DamagedListOf { get; set; }

    public async Task<WriteOutcome> AppendAsync(EnforcementAction action, CancellationToken cancellationToken)
    {
        Func<Task>? before = BeforeNextAppend;
        BeforeNextAppend = null;
        if (before is not null)
        {
            await before();
        }

        return Append(action);
    }

    private WriteOutcome Append(EnforcementAction action)
    {
        lock (_gate)
        {
            if (_actions.FirstOrDefault(a => a.Id == action.Id) is { } stored)
            {
                return StructuralEquality.Same(stored, action) ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict;
            }

            _actions.Add(action);
            _recordedAt[action.Id] = Clock.GetUtcNow();
            return WriteOutcome.Created;
        }
    }

    /// <summary>Reserves a successor without appending it, as a crash between the two writes would leave it.</summary>
    public void ReserveOnly(EnforcementAction successor)
    {
        lock (_gate)
        {
            _successors.TryAdd(successor.Supersedes!.Value, successor);
        }
    }

    public Task<SuccessorAppend> AppendSuccessorAsync(EnforcementAction successor, CancellationToken cancellationToken)
    {
        QxId superseded = successor.Supersedes ?? throw new ArgumentException("A successor must supersede an action.", nameof(successor));
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (!_successors.TryGetValue(superseded, out EnforcementAction? winner))
            {
                winner = successor;
                _successors[superseded] = winner;
            }

            WriteOutcome outcome = WriteOutcome.Created;
            if (_actions.FirstOrDefault(a => a.Id == winner.Id) is { } stored)
            {
                outcome = StructuralEquality.Same(stored, winner) ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict;
            }
            else
            {
                _actions.Add(winner);
                _recordedAt[winner.Id] = Clock.GetUtcNow();
            }

            return Task.FromResult(new SuccessorAppend(winner, outcome));
        }
    }

    /// <summary>How many empty pages <see cref="ListAllAsync"/> still returns before the stored actions.</summary>
    public int EmptyPages { get; set; }

    /// <summary>The most actions one <see cref="ListAllAsync"/> page holds, whatever the caller asks for.</summary>
    public int ListAllPageCap { get; set; } = int.MaxValue;

    /// <summary>How many <see cref="ListAllAsync"/> calls ran.</summary>
    public int ListAllReads { get; private set; }

    /// <summary>An action whose row <see cref="ListAllAsync"/> returns as damaged.</summary>
    public QxId? DamagedAction { get; set; }

    /// <summary>Runs before each <see cref="ListAllAsync"/> read, with its token.</summary>
    public Func<string?, Task>? BeforeListAll { get; set; }

    public async Task<Page<StoredEnforcementAction>> ListAllAsync(int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        ListAllReads++;
        if (BeforeListAll is { } before)
        {
            await before(continuationToken);
        }

        if (EmptyPages > 0 && continuationToken is null or "empty")
        {
            EmptyPages--;
            return new Page<StoredEnforcementAction>([], EmptyPages > 0 ? "empty" : "after-empty");
        }

        string? token = continuationToken == "after-empty" ? null : continuationToken;
        EnforcementAction[] matching = [.. All];
        int offset = token is null ? 0 : int.Parse(token, System.Globalization.CultureInfo.InvariantCulture);
        StoredEnforcementAction[] items = [.. matching.Skip(offset).Take(Math.Min(limit, ListAllPageCap))
            .Select(a => new StoredEnforcementAction(new NodeRef(NodeType.EnforcementAction, a.Id).ToString(), a.Id == DamagedAction ? null : a))];
        int next = offset + items.Length;
        return new Page<StoredEnforcementAction>(items, next < matching.Length ? next.ToString(System.Globalization.CultureInfo.InvariantCulture) : null);
    }

    /// <summary>Newest first, paged like the real stores: the token is the offset of the next item.</summary>
    public async Task<Page<EnforcementAction>> ListAsync(NodeRef subject, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        if (BeforeNextListOf is { } hook && hook.Subject == subject)
        {
            BeforeNextListOf = null;
            await hook.Run();
        }

        if (FailListOf == subject)
        {
            throw new IOException("Storage is away.");
        }

        if (DamagedListOf == subject)
        {
            throw new InvalidDataException("A stored action does not read.");
        }

        if (FailNextList is { } failure)
        {
            FailNextList = null;
            throw failure;
        }

        lock (_gate)
        {
            Lists[subject] = Lists.GetValueOrDefault(subject) + 1;
        }

        EnforcementAction[] matching = [.. All.Where(a => a.Subject == subject && (!HideSuccessors || a.Supersedes is null)).Reverse()];
        int offset = continuationToken is null ? 0 : int.Parse(continuationToken, System.Globalization.CultureInfo.InvariantCulture);
        EnforcementAction[] items = [.. matching.Skip(offset).Take(limit)];
        int next = offset + items.Length;
        return new Page<EnforcementAction>(items, next < matching.Length ? next.ToString(System.Globalization.CultureInfo.InvariantCulture) : null);
    }

    public Task<RecordedEnforcementAction?> GetRecordedAsync(NodeRef subject, QxId actionId, CancellationToken cancellationToken)
    {
        if (FailNextGet is { } failure)
        {
            FailNextGet = null;
            throw failure;
        }

        ThrowIfDamaged(actionId);
        lock (_gate)
        {
            Gets.Add(actionId);
            return Task.FromResult(_actions.FirstOrDefault(a => a.Id == actionId && a.Subject == subject) is { } action
                ? new RecordedEnforcementAction(Read(action), _recordedAt[actionId])
                : null);
        }
    }

    private EnforcementAction Read(EnforcementAction action) => action.Id == ForeignRecord ? action with { Subject = ForeignSubject } : action;

    private void ThrowIfDamaged(QxId actionId)
    {
        if (DamagedRecord == actionId)
        {
            throw new InvalidDataException("The action is malformed.");
        }
    }

    public async Task<Page<RecordedEnforcementAction>> ListRecordedAsync(NodeRef subject, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<EnforcementAction> page = await ListAsync(subject, limit, continuationToken, cancellationToken);
        foreach (EnforcementAction action in page.Items)
        {
            ThrowIfDamaged(action.Id);
        }

        lock (_gate)
        {
            return new Page<RecordedEnforcementAction>([.. page.Items.Select(a => new RecordedEnforcementAction(Read(a), _recordedAt[a.Id]))], page.ContinuationToken);
        }
    }
}
