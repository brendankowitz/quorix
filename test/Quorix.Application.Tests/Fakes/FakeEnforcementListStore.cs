// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.DataLayer.InMemory;
using Quorix.DataLayer.InMemory.Stores;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Fakes;

/// <summary>The in-memory listing, with switches to fail the next insert and to damage a row.</summary>
internal sealed class FakeEnforcementListStore(InMemoryDatabase database) : IEnforcementListStore
{
    private readonly InMemoryEnforcementListStore _inner = new(database);

    /// <summary>When set, the next insert throws this and writes nothing.</summary>
    public Exception? FailNextAdd { get; set; }

    /// <summary>Runs once, before the next insert.</summary>
    public Func<Task>? BeforeNextAdd { get; set; }

    public async Task<WriteOutcome> TryAddAsync(EnforcementListEntry entry, CancellationToken cancellationToken)
    {
        if (BeforeNextAdd is { } before)
        {
            BeforeNextAdd = null;
            await before();
        }

        if (FailNextAdd is { } failure)
        {
            FailNextAdd = null;
            throw failure;
        }

        return await _inner.TryAddAsync(entry, cancellationToken);
    }

    /// <summary>When set, the row of this action comes back as damaged.</summary>
    public QxId? DamagedAction { get; set; }

    /// <summary>The page size of every listing read so far.</summary>
    public List<int> Reads { get; } = [];

    /// <summary>When set, the row of <see cref="DamagedAction"/> has a key that holds no listing ID either.</summary>
    public bool DamagedKey { get; set; }

    public async Task<Page<StoredEnforcementListEntry>> ListAsync(DateTimeOffset from, DateTimeOffset before, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Reads.Add(limit);
        Page<StoredEnforcementListEntry> page = await _inner.ListAsync(from, before, limit, continuationToken, cancellationToken);
        return page with { Items = [.. page.Items.Select(r => r.Entry?.ActionId == DamagedAction ? r with { ListingId = DamagedKey ? null : r.ListingId, Entry = null } : r)] };
    }
}
