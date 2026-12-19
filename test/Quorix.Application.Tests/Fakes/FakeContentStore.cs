// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Fakes;

internal sealed class FakeContentStore : IContentStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<QxId, (Critique Critique, ContentHash Hash)> _critiques = [];
    private readonly Dictionary<QxId, (Retrospective Retrospective, ContentHash Hash)> _retrospectives = [];

    public IReadOnlyCollection<Retrospective> Retrospectives { get { lock (_gate) { return [.. _retrospectives.Values.Select(v => v.Retrospective)]; } } }

    public IReadOnlyCollection<Critique> Critiques { get { lock (_gate) { return [.. _critiques.Values.Select(v => v.Critique)]; } } }

    public Task<WriteOutcome> PublishCritiqueAsync(Critique critique, ContentHash hash, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_critiques.TryGetValue(critique.Id, out (Critique Critique, ContentHash Hash) existing))
            {
                return Task.FromResult(existing.Hash == hash ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict);
            }

            _critiques[critique.Id] = (critique, hash);
            return Task.FromResult(WriteOutcome.Created);
        }
    }

    public Task<WriteOutcome> PublishRetrospectiveAsync(Retrospective retrospective, ContentHash hash, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_retrospectives.TryGetValue(retrospective.Id, out (Retrospective Retrospective, ContentHash Hash) existing))
            {
                return Task.FromResult(existing.Hash == hash ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict);
            }

            _retrospectives[retrospective.Id] = (retrospective, hash);
            return Task.FromResult(WriteOutcome.Created);
        }
    }

    public Task<Critique?> GetCritiqueAsync(QxId critiqueId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_critiques.TryGetValue(critiqueId, out (Critique Critique, ContentHash Hash) v) ? v.Critique : null);
        }
    }

    public Task<Retrospective?> GetRetrospectiveAsync(QxId retrospectiveId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_retrospectives.TryGetValue(retrospectiveId, out (Retrospective Retrospective, ContentHash Hash) v) ? v.Retrospective : null);
        }
    }

    public Task<Page<Critique>> ListCritiquesAsync(NodeRef target, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        Task.FromResult(new Page<Critique>([.. Critiques.Where(c => c.Target == target).OrderBy(c => c.Id)], null));

    public Task<Page<Retrospective>> ListRetrospectivesAsync(QxId thesisId, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        Task.FromResult(new Page<Retrospective>([.. Retrospectives.Where(r => r.Thesis.Id == thesisId).OrderBy(r => r.Id)], null));
}
