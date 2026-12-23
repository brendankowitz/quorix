// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>
/// In-memory <see cref="IAttestationStore"/>: it keeps the histories and attester states and computes the counts from
/// them, the reference the Azure store's incremental counts are tested against.
/// </summary>
public sealed class InMemoryAttestationStore(InMemoryDatabase database) : IAttestationStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task IndexAsync(QxId agentId, QxId claimId, DateTimeOffset at, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            _db.AttestationsByAgent.Add((agentId, at, claimId));
            return Task.CompletedTask;
        }
    }

    public Task<AttestationWrite> TryAddAsync(Attestation attestation, bool counted, long generation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(attestation);
        lock (_db.Gate)
        {
            (QxId, QxId) key = (attestation.ClaimId, attestation.AgentId);
            if (_db.Attestations.ContainsKey(key))
            {
                return Task.FromResult(AttestationWrite.AlreadyExists);
            }

            if (_db.ClosedClaims.Contains(attestation.ClaimId))
            {
                return Task.FromResult(AttestationWrite.Closed);
            }

            ThrowIfUnfinished(attestation.ClaimId);
            if (_db.AttesterStates.GetValueOrDefault(key)?.Overrules(counted, generation) == true)
            {
                return Task.FromResult(AttestationWrite.Outdated);
            }

            _db.Attestations[key] = new AttestationRecord(attestation, [], null);
            _db.AttesterStates[key] = Decided(key, counted, generation) with { OwnerId = attestation.OwnerId, Stance = attestation.Report.Stance };
            return Task.FromResult(AttestationWrite.Written);
        }
    }

    public Task<AttestationWrite> TryCorrectAsync(QxId claimId, QxId agentId, int number, AttestationCorrection correction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(correction);
        ArgumentOutOfRangeException.ThrowIfLessThan(number, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(number, AttestationRecord.MaxCorrections);
        lock (_db.Gate)
        {
            if (!_db.Attestations.TryGetValue((claimId, agentId), out AttestationRecord? stored))
            {
                return Task.FromResult(AttestationWrite.NotFound);
            }

            if (stored.RefusalOf(number) is { } refused)
            {
                return Task.FromResult(refused);
            }

            ThrowIfUnfinished(claimId);
            _db.Attestations[(claimId, agentId)] = stored with { Corrections = stored.Corrections.Add(correction) };
            return Task.FromResult(AttestationWrite.Written);
        }
    }

    public Task<AttestationWrite> TryWithdrawAsync(QxId claimId, QxId agentId, DateTimeOffset at, string salt, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            (QxId, QxId) key = (claimId, agentId);
            if (!_db.Attestations.TryGetValue(key, out AttestationRecord? stored))
            {
                return Task.FromResult(AttestationWrite.NotFound);
            }

            if (stored.WithdrawnAt is not null)
            {
                return Task.FromResult(AttestationWrite.AlreadyExists);
            }

            ThrowIfUnfinished(claimId);
            _db.Attestations[key] = stored with { Withdrawal = new AttestationWithdrawal(at, salt) };
            _db.AttesterStates[key] = _db.AttesterStates[key] with { Withdrawn = true };
            return Task.FromResult(AttestationWrite.Written);
        }
    }

    public Task<AttesterState?> DecideAsync(QxId claimId, QxId agentId, bool counted, long generation, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            (QxId, QxId) key = (claimId, agentId);
            ThrowIfUnfinished(claimId);
            _db.AttesterStates[key] = Decided(key, counted, generation);
            return Task.FromResult<AttesterState?>(_db.AttesterStates[key]);
        }
    }

    public Task<bool> CloseAsync(QxId claimId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            _db.ClosedClaims.Add(claimId);
            return Task.FromResult(Counts(claimId).Reports > 0);
        }
    }

    public Task<AttestationCounts> GetCountsAsync(QxId claimId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Counts(claimId));
        }
    }

    public Task<AttestationRecord?> GetAsync(QxId claimId, QxId agentId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.Attestations.GetValueOrDefault((claimId, agentId)));
        }
    }

    public Task<Page<StoredAttestation>> ListAsync(QxId claimId, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read(
                $"attestations:{claimId}",
                _db.Attestations.Where(a => a.Key.Claim == claimId).Select(a => (a.Key.Agent.ToString(), new StoredAttestation(a.Key.Agent.ToString(), a.Value))),
                limit,
                continuationToken));
        }
    }

    public Task<Page<QxId>> ListByAgentAsync(QxId agentId, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read(
                $"attestations-by-agent:{agentId}",
                _db.AttestationsByAgent.Where(a => a.Agent == agentId).Select(a => (
                    string.Create(CultureInfo.InvariantCulture, $"{DateTimeOffset.MaxValue.UtcTicks - a.At.UtcTicks:D19}:{a.Claim}"),
                    a.Claim)),
                limit,
                continuationToken));
        }
    }

    // The counts are computed from the states on every read, so there is nothing to correct: a step only walks the
    // attesters. Until the last, changes are refused as the interface says.
    public Task<AttestationRecount?> RecountAsync(QxId claimId, int limit, Func<QxId, QxId?, CancellationToken, Task<(bool Counted, long Generation)>> standing, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(standing);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        lock (_db.Gate)
        {
            QxId[] left =
            [
                .. _db.AttesterStates.Keys.Where(k => k.Claim == claimId && (!_db.RecountedTo.TryGetValue(claimId, out QxId last) || k.Agent.CompareTo(last) > 0))
                    .Select(k => k.Agent)
                    .Order(),
            ];
            if (left.Length > limit)
            {
                _db.RecountedTo[claimId] = left[limit - 1];
                return Task.FromResult<AttestationRecount?>(new AttestationRecount(limit, null));
            }

            _db.RecountedTo.Remove(claimId);
            return Task.FromResult<AttestationRecount?>(new AttestationRecount(left.Length, Counts(claimId).Reports));
        }
    }

    private void ThrowIfUnfinished(QxId claimId)
    {
        if (_db.RecountedTo.ContainsKey(claimId))
        {
            throw new DamagedAttestationsException(claimId);
        }
    }

    private AttesterState Decided((QxId, QxId) key, bool counted, long generation) =>
        _db.AttesterStates.GetValueOrDefault(key)?.Decide(counted, generation) ?? new AttesterState(null, null, counted, generation, false);

    private AttestationCounts Counts(QxId claimId)
    {
        AttesterState[] states = [.. _db.AttesterStates.Where(s => s.Key.Claim == claimId).Select(s => s.Value)];
        AttestationStance?[] owners =
        [
            .. states.Where(s => s.Side is not null)
                .GroupBy(s => s.OwnerId)
                .Select(g => AttesterState.SideOf(g.Count(s => s.Side == AttestationStance.Confirm), g.Count(s => s.Side == AttestationStance.Dispute))),
        ];
        return new AttestationCounts(
            owners.Count(s => s == AttestationStance.Confirm),
            owners.Count(s => s == AttestationStance.Dispute),
            states.Count(s => s.Stance is not null),
            _db.ClosedClaims.Contains(claimId));
    }
}
