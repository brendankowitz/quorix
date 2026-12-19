// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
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
            RecordTrigger(thesis.Ref, RetroTrigger.Expiry, thesis.ExpiresAt);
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
            return Task.FromResult(Paging.Read(
                $"theses-by-instrument:{instrument}",
                Latest()
                    .Where(t => t.Instrument == instrument && !(_db.ListingVisibility.TryGetValue(t.Id, out (bool Hidden, long Generation) state) && state.Hidden))
                    .Select(Keyed),
                limit,
                continuationToken));
        }
    }

    public Task<ListingVisibilityResult> SetInstrumentListingVisibilityAsync(Thesis thesis, bool hidden, long generation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(thesis);
        lock (_db.Gate)
        {
            // As the Azure store: every decision records its generation; an older one, or one of the same generation
            // that decided differently, is refused. ListedAt is kept from the first publish, so a restore keeps it.
            bool known = _db.ListingVisibility.TryGetValue(thesis.Id, out (bool Hidden, long Generation) applied);
            ListingVisibilityResult result = known && (generation < applied.Generation || (generation == applied.Generation && hidden != applied.Hidden))
                ? ListingVisibilityResult.Stale
                : known && applied == (hidden, generation) ? ListingVisibilityResult.Unchanged
                : ListingVisibilityResult.Applied;
            if (result == ListingVisibilityResult.Applied)
            {
                _db.ListingVisibility[thesis.Id] = (hidden, generation);
            }

            return Task.FromResult(result);
        }
    }

    public Task<Page<RetrospectiveDue>> ListAwaitingRetrospectiveAsync(QxId agentId, DateTimeOffset asOf, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            HashSet<VersionRef> reviewed = [.. _db.Retrospectives.Values.Select(r => r.Retrospective.Thesis)];
            IEnumerable<(string, RetrospectiveDue)> due = _db.Theses.Values
                .SelectMany(v => v.Values)
                .Select(v => v.Thesis)
                .Where(t => t.AgentId == agentId && !reviewed.Contains(t.Ref))
                .Select(t => Owed(t, asOf))
                .OfType<RetrospectiveDue>()
                .Select(d => (DueKey(d), d));
            return Task.FromResult(Paging.Read($"awaiting:{agentId}", due, limit, continuationToken));
        }
    }

    public Task<RetrospectiveDue?> GetAwaitingRetrospectiveAsync(VersionRef thesis, DateTimeOffset asOf, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            bool reviewed = _db.Retrospectives.Values.Any(r => r.Retrospective.Thesis == thesis);
            return Task.FromResult(!reviewed && Find(thesis.Id, thesis.Version) is { } stored ? Owed(stored, asOf) : null);
        }
    }

    public async Task<IReadOnlyList<RetrospectiveDue>> ListAwaitingRetrospectiveUnindexedAsync(QxId agentId, DateTimeOffset asOf, CancellationToken cancellationToken) =>
        (await ListAwaitingRetrospectiveAsync(agentId, asOf, int.MaxValue - 1, null, cancellationToken)).Items;

    public Task<Page<RetrospectiveReview>> ListReviewedSinceAsync(QxId agentId, DateTimeOffset since, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            IEnumerable<(string, RetrospectiveReview)> reviewed = _db.Retrospectives.Values
                .Select(r => r.Retrospective)
                .Where(r => r.PublishedAt >= since && Find(r.Thesis.Id, r.Thesis.Version)?.AgentId == agentId)
                .Select(r => (ReviewKey(r.Thesis, r.PublishedAt), new RetrospectiveReview(r.Thesis, r.PublishedAt)));
            return Task.FromResult(Paging.Read($"reviewed:{agentId}", reviewed, limit, continuationToken));
        }
    }

    public Task<Page<QxId>> ListThesisIdsAsync(int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read("theses", _db.Theses.Keys.Select(id => (id.ToString(), id)), limit, continuationToken));
        }
    }

    // Every obligation is computed from the stored facts on each read, so there is no index to repair.
    public Task RepairRetrospectiveIndexAsync(VersionRef thesis, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<IReadOnlyList<RetrospectiveTrigger>> ListRetrospectiveTriggersAsync(QxId thesisId, int fromVersion, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult<IReadOnlyList<RetrospectiveTrigger>>([.. _db.Triggers
                .Where(t => t.Key.Thesis.Id == thesisId && t.Key.Thesis.Version >= fromVersion)
                .Select(t => new RetrospectiveTrigger(t.Key.Thesis, t.Key.Trigger, t.Value.At, t.Value.VisibleAt))
                .OrderBy(t => t.Thesis.Version)
                .ThenBy(t => t.Trigger)]);
        }
    }

    public async Task<IReadOnlyList<RetrospectiveTrigger>> ListVersionTriggersAsync(VersionRef thesis, CancellationToken cancellationToken) =>
        [.. (await ListRetrospectiveTriggersAsync(thesis.Id, thesis.Version, cancellationToken)).Where(t => t.Thesis == thesis)];

    // The log holds one entry per trigger history row, logged at the later of its trigger time and when the row was
    // written: the time the Azure adapter gives an entry written with its history row, under the gate here.
    public Task<Page<RetrospectiveLogEntry>> ListRetrospectiveLogAsync(QxId agentId, string fromKey, DateTimeOffset through, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            string first = fromKey;
            string past = RetrospectiveLogEntry.KeyAfter(through);
            IEnumerable<(string, RetrospectiveLogEntry)> entries = _db.Triggers
                .Where(t => Find(t.Key.Thesis.Id, t.Key.Thesis.Version)?.AgentId == agentId)
                .Select(t => new RetrospectiveLogEntry(t.Key.Thesis, t.Key.Trigger, t.Value.At, t.Value.At > t.Value.VisibleAt ? t.Value.At : t.Value.VisibleAt))
                .Select(e => (e.Key, e))
                .Where(e => string.CompareOrdinal(e.Key, first) >= 0 && string.CompareOrdinal(e.Key, past) < 0);
            return Task.FromResult(Paging.Read($"log:{agentId}", entries, limit, continuationToken));
        }
    }

    // Every log entry is written with its trigger, so there is nothing to backfill.
    public Task RepairRetrospectiveLogAsync(VersionRef thesis, CancellationToken cancellationToken) => Task.CompletedTask;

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

            RecordTrigger(thesis, RetroTrigger.Exit, exitedAt);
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
            bool recorded = _db.Resolutions.TryAdd((resolution.Thesis, resolution.ClaimId), resolution);
            _db.ResolutionListedAt.TryAdd((resolution.Thesis, resolution.ClaimId), _db.Clock.GetUtcNow());
            ClaimResolution kept = _db.Resolutions[(resolution.Thesis, resolution.ClaimId)];
            if (kept.Verdict == Verdict.Supported && Find(kept.Thesis.Id, kept.Thesis.Version) is { } thesis && thesis.KillCriteria.Any(k => k.Id == kept.ClaimId))
            {
                RecordTrigger(kept.Thesis, RetroTrigger.KillCriterionMet, kept.ResolvedAt);
            }

            return Task.FromResult(recorded);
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

    public Task<IReadOnlyList<Listed<ClaimResolution>>> GetResolutionsFromAsync(QxId thesisId, int fromVersion, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult<IReadOnlyList<Listed<ClaimResolution>>>([.. _db.Resolutions
                .Where(r => r.Key.Thesis.Id == thesisId && r.Key.Thesis.Version >= fromVersion)
                .OrderBy(r => r.Value.Thesis.Version)
                .ThenBy(r => r.Value.ClaimId)
                .Select(r => new Listed<ClaimResolution>(r.Value, _db.ResolutionListedAt[r.Key]))]);
        }
    }

    // Insert-if-absent, as the Azure store's history row, and only while the version owes nothing yet:
    // called under the gate.
    private void RecordTrigger(VersionRef thesis, RetroTrigger trigger, DateTimeOffset at)
    {
        if (!_db.Retrospectives.Values.Any(r => r.Retrospective.Thesis == thesis))
        {
            _db.Triggers.TryAdd((thesis, trigger), (new DateTimeOffset(at.UtcTicks, TimeSpan.Zero), _db.Clock.GetUtcNow()));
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

    // The version's earliest trigger due at asOf, ignoring whether it was reviewed; null when none is due.
    private RetrospectiveDue? Owed(Thesis thesis, DateTimeOffset asOf)
    {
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

        return triggers.Count > 0 ? triggers.OrderBy(t => t.OwedSince).ThenBy(t => t.Trigger).First() : null;
    }

    // The same order as the Azure index: earliest owed, then thesis and version.
    private static string DueKey(RetrospectiveDue due) => string.Create(
        CultureInfo.InvariantCulture, $"{due.OwedSince.UtcTicks:D19}:{due.Thesis.Id}:{due.Thesis.Version:D6}");

    private static string ReviewKey(VersionRef thesis, DateTimeOffset at) => string.Create(
        CultureInfo.InvariantCulture, $"{at.UtcTicks:D19}:{thesis.Id}:{thesis.Version:D6}");
}
