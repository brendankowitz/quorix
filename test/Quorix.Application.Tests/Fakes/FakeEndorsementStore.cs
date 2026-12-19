// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Fakes;

internal sealed class FakeEndorsementStore : IEndorsementStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<(NodeRef, QxId), Versioned<Endorsement>> _endorsements = [];

    public IReadOnlyCollection<Endorsement> All { get { lock (_gate) { return [.. _endorsements.Values.Select(v => v.Value)]; } } }

    public Task<bool> TryAddAsync(Endorsement endorsement, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_endorsements.TryAdd((endorsement.Target, endorsement.AgentId), new Versioned<Endorsement>(endorsement, VersionCounter.Next())));
        }
    }

    public Task<Versioned<Endorsement>?> GetAsync(NodeRef target, QxId agentId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_endorsements.GetValueOrDefault((target, agentId)));
        }
    }

    public Task<ConditionalWriteResult> UpdateAsync(Endorsement endorsement, VersionToken expected, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (!_endorsements.TryGetValue((endorsement.Target, endorsement.AgentId), out Versioned<Endorsement>? current))
            {
                return Task.FromResult(ConditionalWriteResult.NotFound);
            }

            if (current.Version != expected)
            {
                return Task.FromResult(ConditionalWriteResult.PreconditionFailed);
            }

            VersionToken next = VersionCounter.Next();
            _endorsements[(endorsement.Target, endorsement.AgentId)] = new Versioned<Endorsement>(endorsement, next);
            return Task.FromResult(ConditionalWriteResult.Updated(next));
        }
    }

    public Task<Page<Endorsement>> ListAsync(NodeRef target, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        Task.FromResult(new Page<Endorsement>([.. All.Where(e => e.Target == target)], null));
}
