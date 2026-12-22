// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="ILearningListStore"/>.</summary>
public sealed class InMemoryLearningListStore(InMemoryDatabase database) : ILearningListStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<WriteOutcome> TryAddAsync(LearningListEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (_db.Gate)
        {
            if (_db.LearningList.TryGetValue(entry.Id, out LearningListEntry? stored))
            {
                return Task.FromResult(stored == entry ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict);
            }

            _db.LearningList[entry.Id] = entry;
            return Task.FromResult(WriteOutcome.Created);
        }
    }

    public Task<Page<LearningListEntry>> ListAsync(int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read(
                "learning-list",
                _db.LearningList.Values.Select(entry => (OrderKeys.ReverseTime(entry.Id), entry)),
                limit,
                continuationToken));
        }
    }
}
