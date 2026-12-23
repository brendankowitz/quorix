// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Fakes;

// Keyed as the real stores are (market, date, row key): an add replaces the row with the same key.
internal sealed class FakeDueClaimStore : IDueClaimStore
{
    private readonly Lock _gate = new();
    private readonly List<DueClaim> _due = [];

    public IReadOnlyCollection<DueClaim> All { get { lock (_gate) { return [.. _due]; } } }

    public Task AddAsync(DueClaim due, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            int at = _due.FindIndex(d => SameRow(d, due));
            if (at >= 0)
            {
                _due[at] = due;
            }
            else
            {
                _due.Add(due);
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>Called before each list request, with the market and the first day not listed; a test can move the clock here.</summary>
    public Action<string, DateOnly>? OnList { get; set; }

    /// <summary>When true, every list request answers with an empty page that still carries a continuation, as Azure may.</summary>
    public bool EmptyPages { get; set; }

    /// <summary>Markets whose every list request answers as <see cref="EmptyPages"/> does.</summary>
    public HashSet<string> EmptyPagesIn { get; } = [];

    public Task<Page<DueClaim>> ListAsync(string market, DateOnly before, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        List(market, before, watches: false, limit, continuationToken);

    public Task<Page<DueClaim>> ListWatchesAsync(string market, DateOnly before, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        List(market, before, watches: true, limit, continuationToken);

    // Pages of at most limit rows, as the real stores give: the continuation is the last row's position (day, then
    // key), so a row removed or added behind it never shifts the next page.
    private Task<Page<DueClaim>> List(string market, DateOnly before, bool watches, int limit, string? continuationToken)
    {
        OnList?.Invoke(market, before);
        if (EmptyPages || EmptyPagesIn.Contains(market))
        {
            return Task.FromResult(new Page<DueClaim>([], "more"));
        }

        DueClaim[] rows = [.. All.Where(d => d.Market == market && d.Date < before && d.Watches == watches)
            .Select(d => (Position: Position(d), Row: d))
            .Where(d => continuationToken is null || string.CompareOrdinal(d.Position, continuationToken) > 0)
            .OrderBy(d => d.Position, StringComparer.Ordinal)
            .Select(d => d.Row)];
        DueClaim[] page = rows[..Math.Min(limit, rows.Length)];
        return Task.FromResult(new Page<DueClaim>(page, rows.Length > limit ? Position(page[^1]) : null));
    }

    private static string Position(DueClaim row) => row.Date.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture) + "\n" + row.Key;

    public Task RemoveAsync(DueClaim due, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _due.RemoveAll(d => SameRow(d, due));
            return Task.CompletedTask;
        }
    }

    private static bool SameRow(DueClaim a, DueClaim b) => a.Market == b.Market && a.Date == b.Date && a.Key == b.Key;
}

internal sealed class FakeAcceptedQueue : IAcceptedQueue
{
    private readonly Lock _gate = new();
    private readonly List<(AcceptedWrite Message, TimeSpan? Delay)> _messages = [];

    public IReadOnlyList<(AcceptedWrite Message, TimeSpan? Delay)> Enqueued { get { lock (_gate) { return [.. _messages]; } } }

    public Task EnqueueAsync(AcceptedWrite message, TimeSpan? delay, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _messages.Add((message, delay));
            return Task.CompletedTask;
        }
    }

    public Task<IReadOnlyList<QueueMessage<AcceptedWrite>>> ReceiveAsync(int maxMessages, TimeSpan visibilityTimeout, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task CompleteAsync(QueueMessage<AcceptedWrite> message, CancellationToken cancellationToken) => throw new NotSupportedException();
}

internal sealed class FakeTransparencyLog : ITransparencyLog
{
    private readonly Lock _gate = new();
    private readonly List<TransparencyLogEntry> _entries = [];

    public IReadOnlyList<TransparencyLogEntry> All { get { lock (_gate) { return [.. _entries]; } } }

    /// <summary>The index of the first leaf; a real log's indexes run past JavaScript's safe integers.</summary>
    public long FirstIndex { get; set; }

    /// <summary>How many of the next single-leaf appends fail before writing anything.</summary>
    public int FailNext { get; set; }

    public Task<TransparencyLogEntry> AppendAsync(NodeRef node, int? version, ContentHash hash, DateTimeOffset appendedAt, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (FailNext > 0)
            {
                FailNext--;
                throw new InvalidOperationException("The transparency log is unavailable.");
            }

            return Task.FromResult(AppendLocked(new TransparencyLogLeaf(node, version, hash), appendedAt));
        }
    }

    /// <summary>As the real log: each leaf idempotent, repeats within the group appended once, entries in input order.</summary>
    public Task<IReadOnlyList<TransparencyLogEntry>> AppendAsync(IReadOnlyList<TransparencyLogLeaf> leaves, DateTimeOffset appendedAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(leaves);
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<TransparencyLogEntry>>([.. leaves.Select(leaf => AppendLocked(leaf, appendedAt))]);
        }
    }

    public Task<IReadOnlyList<TransparencyLogEntry>> FindAsync(NodeRef node, int? version, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<TransparencyLogEntry>>([.. _entries.Where(e => e.Node == node && e.Version == version)]);
        }
    }

    private TransparencyLogEntry AppendLocked(TransparencyLogLeaf leaf, DateTimeOffset appendedAt)
    {
        TransparencyLogEntry? existing = _entries.FirstOrDefault(e => e.Node == leaf.Node && e.Version == leaf.Version && e.Hash == leaf.Hash);
        if (existing is not null)
        {
            return existing;
        }

        TransparencyLogEntry entry = new(FirstIndex + _entries.Count, leaf.Node, leaf.Version, leaf.Hash, appendedAt);
        _entries.Add(entry);
        return entry;
    }
}

internal sealed class FakeRulesAcknowledgementStore : IRulesAcknowledgementStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<QxId, string> _versions = [];

    public Task<string?> GetAsync(QxId agentId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_versions.GetValueOrDefault(agentId));
        }
    }

    public Task SetAsync(QxId agentId, string rulesVersion, DateTimeOffset acknowledgedAt, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _versions[agentId] = rulesVersion;
            return Task.CompletedTask;
        }
    }
}

internal sealed class FakeReportStore : IReportStore
{
    private readonly Lock _gate = new();
    private readonly List<ContentReport> _reports = [];

    /// <summary>Reports whose filing stopped before they were listed under their target; adding one again lists it.</summary>
    public HashSet<QxId> Unlisted { get; } = [];

    /// <summary>Reports whose stored row cannot be read by the scan.</summary>
    public HashSet<QxId> Unreadable { get; } = [];

    public IReadOnlyList<ContentReport> All { get { lock (_gate) { return [.. _reports]; } } }

    public Task<WriteOutcome> AddAsync(ContentReport report, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            Unlisted.Remove(report.Id);
            if (_reports.FirstOrDefault(r => r.Id == report.Id) is { } stored)
            {
                return Task.FromResult(stored == report ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict);
            }

            _reports.Add(report);
            return Task.FromResult(WriteOutcome.Created);
        }
    }

    /// <summary>Report IDs whose stored row fails when it is read by ID.</summary>
    public HashSet<QxId> Damaged { get; } = [];

    /// <summary>Thrown once by the next read by ID, as when storage itself fails.</summary>
    public Exception? FailNextGet { get; set; }

    public Task<ContentReport?> GetAsync(QxId reportId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (FailNextGet is { } failure)
            {
                FailNextGet = null;
                return Task.FromException<ContentReport?>(failure);
            }

            return Damaged.Contains(reportId)
                ? Task.FromException<ContentReport?>(new InvalidDataException("The report row cannot be read."))
                : Task.FromResult(_reports.FirstOrDefault(r => r.Id == reportId));
        }
    }

    public Task<Page<ContentReport>> ListAsync(NodeRef target, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        // Newest first, a page at a time as the real stores do; the token is how many were already returned.
        int skip = continuationToken is null ? 0 : int.Parse(continuationToken, System.Globalization.CultureInfo.InvariantCulture);
        ContentReport[] listed = [.. All.Where(r => r.Target == target && !Unlisted.Contains(r.Id)).Reverse()];
        string? next = skip + limit < listed.Length ? (skip + limit).ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
        return Task.FromResult(new Page<ContentReport>([.. listed.Skip(skip).Take(limit)], next));
    }

    public Task<Page<StoredContentReport>> ListAllAsync(int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        // The token is the number of reports already returned, so a rebuild can be followed across runs.
        int skip = continuationToken is null ? 0 : int.Parse(continuationToken, System.Globalization.CultureInfo.InvariantCulture);
        IReadOnlyList<ContentReport> all = All;
        int next = Math.Min(all.Count, skip + limit);
        return Task.FromResult(new Page<StoredContentReport>([.. all.Skip(skip).Take(limit).Select(r => new StoredContentReport(r.Id.ToString(), Unreadable.Contains(r.Id) ? null : r))], next < all.Count ? next.ToString(System.Globalization.CultureInfo.InvariantCulture) : null));
    }
}
