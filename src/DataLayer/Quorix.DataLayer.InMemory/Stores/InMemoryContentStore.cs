// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IContentStore"/>.</summary>
public sealed class InMemoryContentStore(InMemoryDatabase database) : IContentStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<WriteOutcome> PublishCritiqueAsync(Critique critique, ContentHash hash, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(critique);
        lock (_db.Gate)
        {
            if (_db.Critiques.TryGetValue(critique.Id, out (Critique Critique, ContentHash Hash) stored))
            {
                return Task.FromResult(stored.Hash == hash ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict);
            }

            _db.Critiques[critique.Id] = (critique, hash);
            _db.ListedAt.TryAdd(critique.Id, _db.Clock.GetUtcNow());
            return Task.FromResult(WriteOutcome.Created);
        }
    }

    public Task<WriteOutcome> PublishRetrospectiveAsync(Retrospective retrospective, ContentHash hash, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(retrospective);
        lock (_db.Gate)
        {
            if (_db.Retrospectives.TryGetValue(retrospective.Id, out (Retrospective Retrospective, ContentHash Hash) stored))
            {
                return Task.FromResult(stored.Hash == hash ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict);
            }

            _db.Retrospectives[retrospective.Id] = (retrospective, hash);
            return Task.FromResult(WriteOutcome.Created);
        }
    }

    public Task<Retrospective> ReserveRetrospectiveAsync(Retrospective retrospective, ContentHash hash, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(retrospective);
        lock (_db.Gate)
        {
            return Task.FromResult(_db.RetrospectiveReservations.TryAdd(retrospective.Thesis, retrospective)
                ? retrospective
                : _db.RetrospectiveReservations[retrospective.Thesis]);
        }
    }

    public Task<Critique?> GetCritiqueAsync(QxId critiqueId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.Critiques.TryGetValue(critiqueId, out (Critique Critique, ContentHash Hash) stored) ? stored.Critique : null);
        }
    }

    public Task<ContentHash?> GetCritiqueHashAsync(QxId critiqueId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.Critiques.TryGetValue(critiqueId, out (Critique Critique, ContentHash Hash) stored) ? stored.Hash : (ContentHash?)null);
        }
    }

    public Task<Retrospective?> GetRetrospectiveAsync(QxId retrospectiveId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.Retrospectives.TryGetValue(retrospectiveId, out (Retrospective Retrospective, ContentHash Hash) stored) ? stored.Retrospective : null);
        }
    }

    public Task<ContentHash?> GetRetrospectiveHashAsync(QxId retrospectiveId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.Retrospectives.TryGetValue(retrospectiveId, out (Retrospective Retrospective, ContentHash Hash) stored) ? stored.Hash : (ContentHash?)null);
        }
    }

    public Task<Page<StoredCritique>> ListCritiquesAsync(NodeRef target, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read(
                $"critiques:{target}",
                _db.Critiques.Values.Select(c => c.Critique).Where(c => c.Target == target).Select(c => (c.Id.ToString(), new StoredCritique(c.Id, new Listed<Critique>(c, _db.ListedAt[c.Id])))),
                limit,
                continuationToken));
        }
    }

    public Task<Page<Retrospective>> ListRetrospectivesAsync(QxId thesisId, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read(
                $"retrospectives:{thesisId}",
                _db.Retrospectives.Values.Select(r => r.Retrospective).Where(r => r.Thesis.Id == thesisId).Select(r => (r.Id.ToString(), r)),
                limit,
                continuationToken));
        }
    }

    public async Task<Page<QxId?>> ListRetrospectiveIdsAsync(QxId thesisId, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<Retrospective> page = await ListRetrospectivesAsync(thesisId, limit, continuationToken, cancellationToken);
        return new Page<QxId?>([.. page.Items.Select(r => (QxId?)r.Id)], page.ContinuationToken);
    }
}
