// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IThesisStore"/>.</summary>
public sealed class InMemoryThesisStore(InMemoryDatabase database) : IThesisStore
{
    /// <summary>
    /// The most claims one version can hold: the Azure batch takes 100 entities, one of which is the
    /// version row and one the head. Enforced here too so both implementations accept the same writes.
    /// </summary>
    public const int MaxClaimsPerBatch = 98;

    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<WriteOutcome> PublishAsync(Thesis thesis, ContentHash hash, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(thesis);
        if (thesis.Claims.Length > MaxClaimsPerBatch)
        {
            throw new ArgumentException($"A thesis version is written in one batch of at most {MaxClaimsPerBatch} claims; it has {thesis.Claims.Length}.", nameof(thesis));
        }

        lock (_db.Gate)
        {
            if (!_db.Theses.TryGetValue(thesis.Id, out SortedDictionary<int, (Thesis Thesis, ContentHash Hash)>? versions))
            {
                versions = [];
                _db.Theses[thesis.Id] = versions;
            }

            if (versions.TryGetValue(thesis.Version, out (Thesis Thesis, ContentHash Hash) stored))
            {
                return Task.FromResult(stored.Hash == hash ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict);
            }

            versions[thesis.Version] = (thesis, hash);
            _db.ListedAt.TryAdd(thesis.Id, _db.Clock.GetUtcNow());
            _db.ObligationListedAt.TryAdd(thesis.Ref, _db.Clock.GetUtcNow());
            return Task.FromResult(WriteOutcome.Created);
        }
    }

    public Task<Thesis?> GetAsync(QxId thesisId, int? version, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Find(thesisId, version));
        }
    }

    public Task<Page<Listed<Thesis>>> ListByAgentAsync(QxId agentId, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read($"theses-by-agent:{agentId}", Latest().Where(t => t.AgentId == agentId).Select(Keyed), limit, continuationToken));
        }
    }

    public Task<Page<Listed<Thesis>>> ListByInstrumentAsync(InstrumentRef instrument, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read($"theses-by-instrument:{instrument}", Latest().Where(t => t.Instrument == instrument).Select(Keyed), limit, continuationToken));
        }
    }

    public Task<IReadOnlyList<RetrospectiveDue>> ListAwaitingRetrospectiveAsync(QxId agentId, DateTimeOffset asOf, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            HashSet<VersionRef> reviewed = [.. _db.Retrospectives.Values.Select(r => r.Retrospective.Thesis)];
            List<RetrospectiveDue> due = [];
            foreach (Thesis thesis in _db.Theses.Values.SelectMany(v => v.Values).Select(v => v.Thesis).Where(t => t.AgentId == agentId))
            {
                if (reviewed.Contains(thesis.Ref))
                {
                    continue;
                }

                List<RetrospectiveDue> triggers = [];
                if (thesis.ExpiresAt <= asOf)
                {
                    triggers.Add(new RetrospectiveDue(thesis.Ref, RetroTrigger.Expiry, thesis.ExpiresAt));
                }

                foreach (Claim kill in thesis.KillCriteria)
                {
                    if (_db.Resolutions.TryGetValue((thesis.Ref, kill.Id), out ClaimResolution? resolution)
                        && resolution.Verdict == Verdict.Supported
                        && resolution.ResolvedAt <= asOf)
                    {
                        triggers.Add(new RetrospectiveDue(thesis.Ref, RetroTrigger.KillCriterionMet, resolution.ResolvedAt));
                    }
                }

                if (_db.Exits.TryGetValue(thesis.Ref, out DateTimeOffset exitedAt) && exitedAt <= asOf)
                {
                    triggers.Add(new RetrospectiveDue(thesis.Ref, RetroTrigger.Exit, exitedAt));
                }

                if (triggers.Count > 0)
                {
                    due.Add(triggers.OrderBy(t => t.OwedSince).ThenBy(t => t.Trigger).First() with { ListedAt = _db.ObligationListedAt.TryGetValue(thesis.Ref, out DateTimeOffset at) ? at : null });
                }
            }

            return Task.FromResult<IReadOnlyList<RetrospectiveDue>>([.. due.OrderBy(d => d.OwedSince).ThenBy(d => d.Thesis.Id).ThenBy(d => d.Thesis.Version)]);
        }
    }

    public Task RecordExitAsync(VersionRef thesis, DateTimeOffset at, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            if (!_db.Theses.TryGetValue(thesis.Id, out SortedDictionary<int, (Thesis Thesis, ContentHash Hash)>? versions) || !versions.ContainsKey(thesis.Version))
            {
                throw new ArgumentException($"Thesis version {thesis} is not stored.", nameof(thesis));
            }

            DateTimeOffset exitedAt = new(at.UtcTicks, TimeSpan.Zero);
            if (!_db.Exits.TryGetValue(thesis, out DateTimeOffset existing) || exitedAt < existing)
            {
                _db.Exits[thesis] = exitedAt;
            }

            return Task.CompletedTask;
        }
    }

    public Task<bool> TryStampEntryAsync(VersionRef thesis, PriceObservation entry, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.Entries.TryAdd(thesis, entry));
        }
    }

    public Task<PriceObservation?> GetEntryAsync(VersionRef thesis, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult<PriceObservation?>(_db.Entries.TryGetValue(thesis, out PriceObservation entry) ? entry : null);
        }
    }

    public Task<bool> TryRecordResolutionAsync(ClaimResolution resolution, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(resolution);
        if (resolution.Verdict == Verdict.Pending)
        {
            throw new ArgumentException("A pending verdict is the absence of a resolution; record only final verdicts.", nameof(resolution));
        }

        lock (_db.Gate)
        {
            return Task.FromResult(_db.Resolutions.TryAdd((resolution.Thesis, resolution.ClaimId), resolution));
        }
    }

    public Task<IReadOnlyList<ClaimResolution>> GetResolutionsAsync(VersionRef thesis, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult<IReadOnlyList<ClaimResolution>>([.. _db.Resolutions
                .Where(r => r.Key.Thesis == thesis)
                .Select(r => r.Value)
                .OrderBy(r => r.ClaimId)]);
        }
    }

    public Task<IReadOnlyList<ClaimResolution>> GetResolutionsFromAsync(QxId thesisId, int fromVersion, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult<IReadOnlyList<ClaimResolution>>([.. _db.Resolutions
                .Where(r => r.Key.Thesis.Id == thesisId && r.Key.Thesis.Version >= fromVersion)
                .Select(r => r.Value)
                .OrderBy(r => r.Thesis.Version)
                .ThenBy(r => r.ClaimId)]);
        }
    }

    private (string Key, Listed<Thesis> Item) Keyed(Thesis thesis) => (OrderKeys.ReverseTime(thesis.Id), new Listed<Thesis>(thesis, _db.ListedAt[thesis.Id]));

    private IEnumerable<Thesis> Latest() => _db.Theses.Values.Where(v => v.Count > 0).Select(v => v.Values.Last().Thesis);

    private Thesis? Find(QxId thesisId, int? version)
    {
        if (!_db.Theses.TryGetValue(thesisId, out SortedDictionary<int, (Thesis Thesis, ContentHash Hash)>? versions) || versions.Count == 0)
        {
            return null;
        }

        if (version is null)
        {
            return versions.Values.Last().Thesis;
        }

        return versions.TryGetValue(version.Value, out (Thesis Thesis, ContentHash Hash) stored) ? stored.Thesis : null;
    }
}
