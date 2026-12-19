// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary><see cref="IVisibilityOutbox"/> over the shared <see cref="InMemoryDatabase"/>, keyed as the Azure store keys its rows.</summary>
public sealed class InMemoryVisibilityOutbox(InMemoryDatabase database) : IVisibilityOutbox
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<VisibilityMark> MarkAsync(NodeRef subject, VisibilityCause? cause, bool confirmed, DateTimeOffset at, CancellationToken cancellationToken)
    {
        Check(subject);
        DateTimeOffset utc = new(at.UtcTicks, TimeSpan.Zero);
        lock (_db.Gate)
        {
            string key = Key(subject, cause);
            PendingVisibility? existing = _db.VisibilityOutbox.GetValueOrDefault(key);
            VisibilityMark mark = new(subject, cause, existing?.Mark.Generation + 1 ?? VisibilityMark.FirstGeneration());
            _db.VisibilityOutbox[key] = new PendingVisibility(mark, utc, confirmed || existing?.Confirmed == true, 0, utc, _db.NextToken());
            if (subject.Type is NodeType.Agent or NodeType.Owner)
            {
                _db.VisibilitySubjects.Add(subject);
            }

            return Task.FromResult(mark);
        }
    }

    public Task<PendingVisibility?> GetAsync(NodeRef subject, VisibilityCause? cause, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.VisibilityOutbox.GetValueOrDefault(Key(subject, cause)));
        }
    }

    public Task<bool> CompleteAsync(VisibilityMark mark, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mark);
        lock (_db.Gate)
        {
            string key = Key(mark.Subject, mark.Cause);
            bool settled = _db.VisibilityOutbox.TryGetValue(key, out PendingVisibility? pending)
                && pending.Mark.Generation == mark.Generation
                && _db.VisibilityOutbox.Remove(key);
            return Task.FromResult(settled);
        }
    }

    public Task<bool> DeferAsync(PendingVisibility pending, DateTimeOffset nextAttemptAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pending);
        lock (_db.Gate)
        {
            string key = Key(pending.Mark.Subject, pending.Mark.Cause);
            if (!_db.VisibilityOutbox.TryGetValue(key, out PendingVisibility? stored) || stored.Version != pending.Version)
            {
                return Task.FromResult(false);
            }

            _db.VisibilityOutbox[key] = stored with
            {
                Attempts = stored.Attempts + 1,
                NextAttemptAt = new DateTimeOffset(nextAttemptAt.UtcTicks, TimeSpan.Zero),
                Version = _db.NextToken(),
            };
            return Task.FromResult(true);
        }
    }

    public Task<Page<PendingVisibility>> ListAsync(int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read("visibility-outbox", _db.VisibilityOutbox.Select(e => (e.Key, e.Value)), limit, continuationToken));
        }
    }

    public Task<Page<NodeRef>> ListSubjectsAsync(int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read("visibility-subjects", _db.VisibilitySubjects.Select(s => (s.ToString(), s)), limit, continuationToken));
        }
    }

    // The Azure row key: subject, then the cause's subject and action, or "-" for none.
    private static string Key(NodeRef subject, VisibilityCause? cause) =>
        cause is null ? $"{subject}|-" : $"{subject}|{cause.Subject}|{cause.ActionId}";

    private static void Check(NodeRef subject)
    {
        if (!VisibilityWork.IsWalkable(subject.Type))
        {
            throw new ArgumentException("Visibility is recomputed for owners, agents, theses and retrospectives only.", nameof(subject));
        }
    }
}
