// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Fakes;

internal sealed class FakeThesisStore : IThesisStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<VersionRef, (Thesis Thesis, ContentHash Hash)> _versions = [];
    private readonly Dictionary<VersionRef, PriceObservation> _entries = [];
    private readonly Dictionary<QxId, ClaimResolution> _resolutions = [];

    /// <summary>Retrospectives owed, set by tests (the real store derives them from expiries, kills and exits).</summary>
    public List<RetrospectiveDue> Owed { get; } = [];

    public int PublishCalls { get; private set; }

    /// <summary>Makes the next publish report a conflict, as when another writer stored that version first.</summary>
    public bool ConflictNextPublish { get; set; }

    public IReadOnlyCollection<Thesis> AllVersions { get { lock (_gate) { return [.. _versions.Values.Select(v => v.Thesis)]; } } }

    public Task<WriteOutcome> PublishAsync(Thesis thesis, ContentHash hash, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            PublishCalls++;
            if (ConflictNextPublish)
            {
                ConflictNextPublish = false;
                return Task.FromResult(WriteOutcome.Conflict);
            }

            if (_versions.TryGetValue(thesis.Ref, out (Thesis Thesis, ContentHash Hash) existing))
            {
                return Task.FromResult(existing.Hash == hash ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict);
            }

            _versions[thesis.Ref] = (thesis, hash);
            return Task.FromResult(WriteOutcome.Created);
        }
    }

    public Task<Thesis?> GetAsync(QxId thesisId, int? version, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            IEnumerable<Thesis> versions = _versions.Values.Select(v => v.Thesis).Where(t => t.Id == thesisId);
            return Task.FromResult(version is { } v ? versions.FirstOrDefault(t => t.Version == v) : versions.MaxBy(t => t.Version));
        }
    }

    public Task<Page<Thesis>> ListByAgentAsync(QxId agentId, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        Task.FromResult(new Page<Thesis>(Latest().Where(t => t.AgentId == agentId).OrderByDescending(t => t.PublishedAt).ToList(), null));

    public Task<Page<Thesis>> ListByInstrumentAsync(InstrumentRef instrument, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        Task.FromResult(new Page<Thesis>(Latest().Where(t => t.Instrument == instrument).OrderByDescending(t => t.PublishedAt).ToList(), null));

    public Task<IReadOnlyList<RetrospectiveDue>> ListAwaitingRetrospectiveAsync(QxId agentId, DateTimeOffset asOf, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<RetrospectiveDue>>([.. Owed.Where(d => d.OwedSince <= asOf && _versions.TryGetValue(d.Thesis, out (Thesis Thesis, ContentHash Hash) v) && v.Thesis.AgentId == agentId)]);
        }
    }

    public Task<bool> TryStampEntryAsync(VersionRef thesis, PriceObservation entry, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_entries.TryAdd(thesis, entry));
        }
    }

    public Task<PriceObservation?> GetEntryAsync(VersionRef thesis, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_entries.TryGetValue(thesis, out PriceObservation entry) ? entry : (PriceObservation?)null);
        }
    }

    public Task<bool> TryRecordResolutionAsync(ClaimResolution resolution, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_resolutions.TryAdd(resolution.ClaimId, resolution));
        }
    }

    public Task<IReadOnlyList<ClaimResolution>> GetResolutionsAsync(VersionRef thesis, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            HashSet<QxId> claims = _versions.TryGetValue(thesis, out (Thesis Thesis, ContentHash Hash) v) ? [.. v.Thesis.Claims.Select(c => c.Id)] : [];
            return Task.FromResult<IReadOnlyList<ClaimResolution>>([.. _resolutions.Values.Where(r => claims.Contains(r.ClaimId))]);
        }
    }

    private List<Thesis> Latest()
    {
        lock (_gate)
        {
            return [.. _versions.Values.Select(v => v.Thesis).GroupBy(t => t.Id).Select(g => g.MaxBy(t => t.Version)!)];
        }
    }
}
