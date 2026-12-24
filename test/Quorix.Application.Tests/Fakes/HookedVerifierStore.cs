// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Fakes;

/// <summary>An <see cref="IVerifierStore"/> that lets a test act at a chosen write: throw as a crash would, or change something first.</summary>
internal sealed class HookedVerifierStore(IVerifierStore inner) : IVerifierStore
{
    /// <summary>Runs before each write, with the role, the case or the claim ID of the task-list row being written.</summary>
    public Func<object, Task>? BeforeWrite { get; set; }

    /// <summary>Runs after each write, with the same.</summary>
    public Func<object, Task>? AfterWrite { get; set; }

    /// <summary>The claim whose verification cannot be read: what a malformed row would throw.</summary>
    public QxId? Unreadable { get; set; }

    /// <summary>The agent whose role cannot be read.</summary>
    public QxId? UnreadableRole { get; set; }

    public Task<Versioned<VerifierRole>?> GetRoleAsync(QxId agentId, CancellationToken cancellationToken) =>
        agentId == UnreadableRole ? throw new InvalidDataException("The row is malformed.") : inner.GetRoleAsync(agentId, cancellationToken);

    public Task<ConditionalWriteResult> SaveRoleAsync(VerifierRole role, VersionToken? expected, CancellationToken cancellationToken) =>
        WriteAsync(role, () => inner.SaveRoleAsync(role, expected, cancellationToken));

    public Task<Page<QxId>> ListRolesAsync(int limit, string? continuationToken, CancellationToken cancellationToken) =>
        inner.ListRolesAsync(limit, continuationToken, cancellationToken);

    /// <summary>How many times a verification was read.</summary>
    public int CaseReads { get; private set; }

    public Task<Versioned<VerifierCase>?> GetCaseAsync(QxId claimId, CancellationToken cancellationToken)
    {
        CaseReads++;
        return claimId == Unreadable ? throw new FormatException("The row is malformed.") : inner.GetCaseAsync(claimId, cancellationToken);
    }

    public Task<ConditionalWriteResult> SaveCaseAsync(VerifierCase verification, VersionToken? expected, CancellationToken cancellationToken) =>
        WriteAsync(verification, () => inner.SaveCaseAsync(verification, expected, cancellationToken));

    public Task AddTaskAsync(QxId agentId, QxId claimId, CancellationToken cancellationToken) => WriteAsync(claimId, () => inner.AddTaskAsync(agentId, claimId, cancellationToken));

    public Task RemoveTaskAsync(QxId agentId, QxId claimId, CancellationToken cancellationToken) => WriteAsync(claimId, () => inner.RemoveTaskAsync(agentId, claimId, cancellationToken));

    public Task<Page<QxId>> ListTasksAsync(QxId agentId, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        inner.ListTasksAsync(agentId, limit, continuationToken, cancellationToken);

    private async Task<ConditionalWriteResult> WriteAsync(object written, Func<Task<ConditionalWriteResult>> write)
    {
        await (BeforeWrite?.Invoke(written) ?? Task.CompletedTask);
        ConditionalWriteResult result = await write();
        await (AfterWrite?.Invoke(written) ?? Task.CompletedTask);
        return result;
    }

    private async Task WriteAsync(object written, Func<Task> write)
    {
        await (BeforeWrite?.Invoke(written) ?? Task.CompletedTask);
        await write();
        await (AfterWrite?.Invoke(written) ?? Task.CompletedTask);
    }
}
