// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IReportStore"/>: append-only, idempotent by report ID, listed newest first.</summary>
public sealed class InMemoryReportStore(InMemoryDatabase database) : IReportStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<WriteOutcome> AddAsync(ContentReport report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        lock (_db.Gate)
        {
            if (_db.Reports.TryGetValue(report.Id, out ContentReport? stored))
            {
                return Task.FromResult(stored == report ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict);
            }

            _db.Reports[report.Id] = report;
            return Task.FromResult(WriteOutcome.Created);
        }
    }

    public Task<ContentReport?> GetAsync(QxId reportId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.Reports.GetValueOrDefault(reportId));
        }
    }

    public Task<Page<ContentReport>> ListAsync(NodeRef target, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read(
                $"reports:{target}",
                _db.Reports.Values.Where(r => r.Target == target).Select(r => (OrderKeys.ReverseTime(r.Id) + ":" + r.Id, r)),
                limit,
                continuationToken));
        }
    }

    public Task<Page<StoredContentReport>> ListAllAsync(int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read("reports:all", _db.Reports.Values.Select(r => (r.Id.ToString(), new StoredContentReport(r.Id.ToString(), r))), limit, continuationToken));
        }
    }
}
