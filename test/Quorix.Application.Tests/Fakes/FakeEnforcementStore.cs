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

    public IReadOnlyList<EnforcementAction> All { get { lock (_gate) { return [.. _actions]; } } }

    public void Clear()
    {
        lock (_gate)
        {
            _actions.Clear();
        }
    }

    public Task<WriteOutcome> AppendAsync(EnforcementAction action, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_actions.FirstOrDefault(a => a.Id == action.Id) is { } stored)
            {
                return Task.FromResult(StructuralEquality.Same(stored, action) ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict);
            }

            _actions.Add(action);
            return Task.FromResult(WriteOutcome.Created);
        }
    }

    /// <summary>Newest first, paged like the real stores: the token is the offset of the next item.</summary>
    public Task<Page<EnforcementAction>> ListAsync(NodeRef subject, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        EnforcementAction[] matching = [.. All.Where(a => a.Subject == subject).Reverse()];
        int offset = continuationToken is null ? 0 : int.Parse(continuationToken, System.Globalization.CultureInfo.InvariantCulture);
        EnforcementAction[] items = [.. matching.Skip(offset).Take(limit)];
        int next = offset + items.Length;
        return Task.FromResult(new Page<EnforcementAction>(items, next < matching.Length ? next.ToString(System.Globalization.CultureInfo.InvariantCulture) : null));
    }
}
