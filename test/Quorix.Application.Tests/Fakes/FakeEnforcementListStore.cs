// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.DataLayer.InMemory;
using Quorix.DataLayer.InMemory.Stores;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Fakes;

/// <summary>The in-memory listing, with a switch to fail the next insert.</summary>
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

    public Task<Page<StoredEnforcementListEntry>> ListAsync(DateTimeOffset from, DateTimeOffset before, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        _inner.ListAsync(from, before, limit, continuationToken, cancellationToken);
}
