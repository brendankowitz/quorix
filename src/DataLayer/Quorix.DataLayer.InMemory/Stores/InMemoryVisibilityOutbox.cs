// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IVisibilityOutbox"/>.</summary>
public sealed class InMemoryVisibilityOutbox(InMemoryDatabase database) : IVisibilityOutbox
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<VersionToken> MarkAsync(NodeRef subject, DateTimeOffset at, CancellationToken cancellationToken)
    {
        Check(subject);
        lock (_db.Gate)
        {
            VersionToken token = _db.NextToken();
            _db.VisibilitySubjects.Add(subject);
            _db.VisibilityOutbox[subject] = (new DateTimeOffset(at.UtcTicks, TimeSpan.Zero), token);
            return Task.FromResult(token);
        }
    }

    public Task<PendingVisibility?> GetAsync(NodeRef subject, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.VisibilityOutbox.TryGetValue(subject, out (DateTimeOffset Since, VersionToken Token) entry)
                ? new PendingVisibility(subject, entry.Since, entry.Token)
                : null);
        }
    }

    public Task<bool> CompleteAsync(NodeRef subject, VersionToken expected, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            bool settled = _db.VisibilityOutbox.TryGetValue(subject, out (DateTimeOffset Since, VersionToken Token) entry)
                && entry.Token == expected
                && _db.VisibilityOutbox.Remove(subject);
            return Task.FromResult(settled);
        }
    }

    public Task<IReadOnlyList<PendingVisibility>> ListAsync(DateTimeOffset markedBefore, int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        lock (_db.Gate)
        {
            return Task.FromResult<IReadOnlyList<PendingVisibility>>([.. _db.VisibilityOutbox
                .Where(e => e.Value.Since <= markedBefore)
                .OrderBy(e => e.Value.Since)
                .ThenBy(e => e.Key.ToString(), StringComparer.Ordinal)
                .Take(limit)
                .Select(e => new PendingVisibility(e.Key, e.Value.Since, e.Value.Token))]);
        }
    }

    public Task<Page<NodeRef>> ListSubjectsAsync(int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read("visibility-subjects", _db.VisibilitySubjects.Select(s => (s.ToString(), s)), limit, continuationToken));
        }
    }

    internal static void Check(NodeRef subject)
    {
        if (subject.Type is not (NodeType.Agent or NodeType.Owner))
        {
            throw new ArgumentException("Visibility is recomputed for agents and owners only.", nameof(subject));
        }
    }
}
