// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.DataLayer.InMemory.Stores;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Fakes;

/// <summary>The queue, with a step a test runs before a case is opened, a decision is recorded or the last decision is read.</summary>
internal sealed class HookedCaseStore : IReportCaseStore
{
    public InMemoryReportCaseStore Inner { get; set; } = null!;

    public Func<Task> OnOpen { get; set; } = () => Task.CompletedTask;

    public Func<Task> OnDecide { get; set; } = () => Task.CompletedTask;

    public Func<NodeRef, Task> OnRead { get; set; } = _ => Task.CompletedTask;

    public async Task<ReportCase> AttachAsync(NodeRef target, QxId reportId, DateTimeOffset attachedAt, CancellationToken cancellationToken)
    {
        await OnOpen();
        return await Inner.AttachAsync(target, reportId, attachedAt, cancellationToken);
    }

    public async Task<DateTimeOffset?> LastDecidedAtAsync(NodeRef target, CancellationToken cancellationToken)
    {
        await OnRead(target);
        return await Inner.LastDecidedAtAsync(target, cancellationToken);
    }

    public Task<ReportCase?> GetOpenAsync(NodeRef target, CancellationToken cancellationToken) => Inner.GetOpenAsync(target, cancellationToken);

    public Task<Page<ReportCase>> ListOpenAsync(int limit, string? continuationToken, CancellationToken cancellationToken) => Inner.ListOpenAsync(limit, continuationToken, cancellationToken);

    public async Task<ReportDecision> DecideAsync(ReportDecision decision, CancellationToken cancellationToken)
    {
        await OnDecide();
        return await Inner.DecideAsync(decision, cancellationToken);
    }

    public Task<ReportDecision?> GetDecisionAsync(NodeRef target, QxId caseId, CancellationToken cancellationToken) => Inner.GetDecisionAsync(target, caseId, cancellationToken);

    public Task CloseAsync(ReportDecision decision, CancellationToken cancellationToken) => Inner.CloseAsync(decision, cancellationToken);

    public async Task<bool> TryReplaceOpenAsync(ReportCase? read, ReportCase replacement, CancellationToken cancellationToken)
    {
        await OnOpen();
        return await Inner.TryReplaceOpenAsync(read, replacement, cancellationToken);
    }

    public Task<bool> AllLinkedAsync(CancellationToken cancellationToken) => Inner.AllLinkedAsync(cancellationToken);

    public Task MarkAllLinkedAsync(CancellationToken cancellationToken) => Inner.MarkAllLinkedAsync(cancellationToken);
}
