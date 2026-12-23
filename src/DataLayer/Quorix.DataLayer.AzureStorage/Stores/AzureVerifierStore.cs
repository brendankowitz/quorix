// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary><see cref="IVerifierStore"/> over <c>VerifierTasks</c> (roles and cases) and <c>VerifierTasksByAgent</c>.</summary>
public sealed class AzureVerifierStore(StorageTables tables) : IVerifierStore
{
    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<Versioned<VerifierRole>?> GetRoleAsync(QxId agentId, CancellationToken cancellationToken) =>
        await _tables.VerifierTasks.GetAsync(VerifierEntities.RolePartition, agentId.ToString(), cancellationToken) is { } row
            ? new Versioned<VerifierRole>(VerifierEntities.ToRole(row), row.Token())
            : null;

    public Task<ConditionalWriteResult> SaveRoleAsync(VerifierRole role, VersionToken? expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(role);
        return _tables.VerifierTasks.SaveAsync(VerifierEntities.Role(role), expected, cancellationToken);
    }

    public async Task<Page<QxId>> ListRolesAsync(int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<TableEntity> page = await _tables.VerifierTasks.QueryPageAsync(VerifierEntities.RolePartition, null, limit, continuationToken, cancellationToken);
        return new Page<QxId>([.. page.Items.Select(VerifierEntities.RoleAgent)], page.ContinuationToken);
    }

    public async Task<Versioned<VerifierCase>?> GetCaseAsync(QxId claimId, CancellationToken cancellationToken) =>
        await _tables.VerifierTasks.GetAsync(StorageKeys.ObjectPartition(claimId), VerifierEntities.CaseRow, cancellationToken) is { } row
            ? new Versioned<VerifierCase>(VerifierEntities.ToCase(row), row.Token())
            : null;

    public Task<ConditionalWriteResult> SaveCaseAsync(VerifierCase verification, VersionToken? expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(verification);
        if (!verification.Tasks.All(t => t.IsConsistent))
        {
            throw new ArgumentException("A task and its report do not agree.", nameof(verification));
        }

        return _tables.VerifierTasks.SaveAsync(VerifierEntities.Case(verification), expected, cancellationToken);
    }

    public Task AddTaskAsync(QxId agentId, QxId claimId, CancellationToken cancellationToken) =>
        _tables.VerifierTasksByAgent.UpsertEntityAsync(new TableEntity(agentId.ToString(), claimId.ToString()), TableUpdateMode.Replace, cancellationToken);

    public Task RemoveTaskAsync(QxId agentId, QxId claimId, CancellationToken cancellationToken) =>
        _tables.VerifierTasksByAgent.DeleteIfExistsAsync(agentId.ToString(), claimId.ToString(), cancellationToken);

    public async Task<Page<QxId>> ListTasksAsync(QxId agentId, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<TableEntity> page = await _tables.VerifierTasksByAgent.QueryPageAsync(agentId.ToString(), null, limit, continuationToken, cancellationToken);
        return new Page<QxId>(
            [.. page.Items.Select(r => QxId.TryParse(r.RowKey, out QxId claim) ? claim : throw Values.Malformed(r, "RowKey"))],
            page.ContinuationToken);
    }
}
