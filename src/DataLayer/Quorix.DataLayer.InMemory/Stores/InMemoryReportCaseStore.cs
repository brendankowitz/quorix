// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IReportCaseStore"/>: one open case per target, one decision per case.</summary>
public sealed class InMemoryReportCaseStore(InMemoryDatabase database) : IReportCaseStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<WriteOutcome> TryOpenAsync(ReportCase reportCase, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reportCase);
        lock (_db.Gate)
        {
            return Task.FromResult(_db.OpenReportCases.TryAdd(reportCase.Target, reportCase) ? WriteOutcome.Created : WriteOutcome.AlreadyExists);
        }
    }

    public Task<ReportCase?> GetOpenAsync(NodeRef target, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.OpenReportCases.GetValueOrDefault(target));
        }
    }

    public Task<Page<ReportCase>> ListOpenAsync(int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read("report-cases:open", _db.OpenReportCases.Values.Select(c => (c.Target.ToString(), c)), limit, continuationToken));
        }
    }

    public Task<ReportDecision> DecideAsync(ReportDecision decision, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(decision);
        lock (_db.Gate)
        {
            _db.ReportDecisions.TryAdd((decision.Target, decision.CaseId), decision);
            return Task.FromResult(_db.ReportDecisions[(decision.Target, decision.CaseId)]);
        }
    }

    public Task<ReportDecision?> GetDecisionAsync(NodeRef target, QxId caseId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.ReportDecisions.GetValueOrDefault((target, caseId)));
        }
    }

    public Task<DateTimeOffset?> LastDecidedAtAsync(NodeRef target, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            DateTimeOffset[] decided = [.. _db.ReportDecisions.Values.Where(d => d.Target == target).Select(d => d.DecidedAt)];
            return Task.FromResult<DateTimeOffset?>(decided.Length == 0 ? null : decided.Max());
        }
    }

    public Task CloseAsync(NodeRef target, QxId caseId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            if (_db.OpenReportCases.TryGetValue(target, out ReportCase? open) && open.Id == caseId)
            {
                _db.OpenReportCases.Remove(target);
            }
        }

        return Task.CompletedTask;
    }
}
