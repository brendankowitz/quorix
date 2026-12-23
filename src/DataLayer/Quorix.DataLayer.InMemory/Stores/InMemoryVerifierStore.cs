// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IVerifierStore"/>.</summary>
public sealed class InMemoryVerifierStore(InMemoryDatabase database) : IVerifierStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<Versioned<VerifierRole>?> GetRoleAsync(QxId agentId, CancellationToken cancellationToken) => GetAsync(_db.VerifierRoles, agentId);

    public Task<ConditionalWriteResult> SaveRoleAsync(VerifierRole role, VersionToken? expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(role);
        return SaveAsync(_db.VerifierRoles, role.AgentId, role, expected);
    }

    public Task<Page<QxId>> ListRolesAsync(int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read("verifier-roles", _db.VerifierRoles.Select(r => (r.Key.ToString(), r.Key)), limit, continuationToken));
        }
    }

    public Task<Versioned<VerifierCase>?> GetCaseAsync(QxId claimId, CancellationToken cancellationToken) => GetAsync(_db.VerifierCases, claimId);

    public Task<ConditionalWriteResult> SaveCaseAsync(VerifierCase verification, VersionToken? expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(verification);
        if (!verification.Tasks.All(t => t.IsConsistent))
        {
            throw new ArgumentException("A task and its report do not agree.", nameof(verification));
        }

        return SaveAsync(_db.VerifierCases, verification.ClaimId, verification, expected);
    }

    public Task AddTaskAsync(QxId agentId, QxId claimId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            _db.VerifierTasks.Add((agentId, claimId));
            return Task.CompletedTask;
        }
    }

    public Task RemoveTaskAsync(QxId agentId, QxId claimId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            _db.VerifierTasks.Remove((agentId, claimId));
            return Task.CompletedTask;
        }
    }

    public Task<Page<QxId>> ListTasksAsync(QxId agentId, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read(
                $"verifier-tasks:{agentId}",
                _db.VerifierTasks.Where(t => t.Agent == agentId).Select(t => (t.Claim.ToString(), t.Claim)),
                limit,
                continuationToken));
        }
    }

    private Task<Versioned<T>?> GetAsync<T>(Dictionary<QxId, Versioned<T>> rows, QxId id)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(rows.GetValueOrDefault(id));
        }
    }

    private Task<ConditionalWriteResult> SaveAsync<T>(Dictionary<QxId, Versioned<T>> rows, QxId id, T value, VersionToken? expected)
    {
        lock (_db.Gate)
        {
            Versioned<T>? stored = rows.GetValueOrDefault(id);
            if (stored is null && expected is not null)
            {
                return Task.FromResult(ConditionalWriteResult.NotFound);
            }

            if (stored is not null && stored.Version != expected)
            {
                return Task.FromResult(ConditionalWriteResult.PreconditionFailed);
            }

            rows[id] = new Versioned<T>(value, _db.NextToken());
            return Task.FromResult(ConditionalWriteResult.Updated(rows[id].Version));
        }
    }
}
