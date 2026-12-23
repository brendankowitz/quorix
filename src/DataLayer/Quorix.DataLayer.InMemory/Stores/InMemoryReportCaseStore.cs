// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IReportCaseStore"/>: one open case per target, one decision per case.</summary>
public sealed class InMemoryReportCaseStore(InMemoryDatabase database) : IReportCaseStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<ReportCase> AttachAsync(NodeRef target, QxId reportId, DateTimeOffset attachedAt, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            ReportCase next = _db.OpenReportCases.TryGetValue(target, out ReportCase? open)
                ? open.Attach(reportId, attachedAt)
                : ReportCase.Open(target, reportId, attachedAt);
            _db.OpenReportCases[target] = next;
            return Task.FromResult(next);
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

    public Task CloseAsync(ReportDecision decision, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(decision);
        lock (_db.Gate)
        {
            if (_db.OpenReportCases.TryGetValue(decision.Target, out ReportCase? open))
            {
                if (open.AfterDecision(decision.CaseId, decision.Revision, decision.Outcome == ReportOutcome.Removed) is { } next)
                {
                    _db.OpenReportCases[decision.Target] = next;
                }
                else
                {
                    _db.OpenReportCases.Remove(decision.Target);
                }
            }
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Stores an open case as the build before cases knew their reports left it: no count, no report IDs, not
    /// linked. This adapter keeps nothing between runs, so it has such a case only when a test puts one here.
    /// </summary>
    public void OpenUnlinked(NodeRef target, QxId caseId, DateTimeOffset openedAt)
    {
        lock (_db.Gate)
        {
            _db.OpenReportCases[target] = new ReportCase(caseId, target, openedAt) { Linked = false };
        }
    }

    /// <summary>Puts the queue in the state of a deployment on which the rebuild job has never finished, for a test.</summary>
    public void ForgetLinked()
    {
        lock (_db.Gate)
        {
            _db.ReportCasesLinked = false;
        }
    }

    public Task<bool> AllLinkedAsync(CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.ReportCasesLinked);
        }
    }

    public Task MarkAllLinkedAsync(CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            _db.ReportCasesLinked = true;
        }

        return Task.CompletedTask;
    }

    public Task<bool> TryReplaceOpenAsync(ReportCase? read, ReportCase replacement, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        lock (_db.Gate)
        {
            if (_db.OpenReportCases.GetValueOrDefault(replacement.Target) != read)
            {
                return Task.FromResult(false);
            }

            _db.OpenReportCases[replacement.Target] = replacement;
            return Task.FromResult(true);
        }
    }
}
