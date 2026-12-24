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
            foreach (Claim claim in thesis.Claims)
            {
                _db.ClaimVersions.TryAdd((thesis.Id, claim.Id), thesis.Version);
            }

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

    public Task<Thesis?> GetBoundedAsync(QxId thesisId, int? version, CancellationToken cancellationToken) => GetAsync(thesisId, version, cancellationToken);

    public Task<ContentHash?> GetHashAsync(QxId thesisId, int? version, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            if (!_db.Theses.TryGetValue(thesisId, out SortedDictionary<int, (Thesis Thesis, ContentHash Hash)>? versions) || versions.Count == 0)
            {
                return Task.FromResult<ContentHash?>(null);
            }

            if (version is null)
            {
                return Task.FromResult<ContentHash?>(versions.Values.Last().Hash);
            }

            return Task.FromResult<ContentHash?>(versions.TryGetValue(version.Value, out (Thesis Thesis, ContentHash Hash) stored) ? stored.Hash : null);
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
            _db.ObligationPointers.RemoveWhere(p => reviewed.Contains(p.Thesis));
            List<(string, RetrospectiveDue)> due = [.. _db.Theses.Values
                .SelectMany(v => v.Values)
                .Select(v => v.Thesis)
                .Where(t => t.AgentId == agentId && !reviewed.Contains(t.Ref))
                .Select(t => Owed(t, asOf))
                .OfType<RetrospectiveDue>()
                .Select(d => (DueKey(d.OwedSince, d.Thesis), d))];
            foreach ((VersionRef thesis, DateTimeOffset owedSince) in _db.ObligationPointers.Where(p => p.OwedSince <= asOf))
            {
                // A forwarding pointer: listed at its old place too, with the current obligation, until reviewed.
                if (Find(thesis.Id, thesis.Version) is { } stored && stored.AgentId == agentId && Owed(stored, asOf) is { } current)
                {
                    due.Add((DueKey(owedSince, thesis), current));
                }
            }

            Page<RetrospectiveDue> page = Paging.Read($"awaiting:{agentId}", due, limit, continuationToken);
            List<RetrospectiveDue> listed = [];
            foreach (RetrospectiveDue owed in page.Items)
            {
                if (!listed.Exists(d => d.Thesis == owed.Thesis))
                {
                    listed.Add(owed);
                }
            }

            return Task.FromResult(new Page<RetrospectiveDue>(listed, page.ContinuationToken));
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

    public Task<Page<QxId>> ListThesisIdsAsync(int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read("theses", _db.Theses.Keys.Select(id => (id.ToString(), id)), limit, continuationToken));
        }
    }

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

    public Task RecordExitAsync(VersionRef thesis, DateTimeOffset at, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            if (!_db.Theses.TryGetValue(thesis.Id, out SortedDictionary<int, (Thesis Thesis, ContentHash Hash)>? versions) || !versions.ContainsKey(thesis.Version))
            {
                throw new ArgumentException($"Thesis version {thesis} is not stored.", nameof(thesis));
            }

            DateTimeOffset? before = Earliest(thesis);
            DateTimeOffset exitedAt = new(at.UtcTicks, TimeSpan.Zero);
            if (!_db.Exits.TryGetValue(thesis, out DateTimeOffset existing) || exitedAt < existing)
            {
                _db.Exits[thesis] = exitedAt;
            }

            RecordTrigger(thesis, RetroTrigger.Exit, exitedAt);
            KeepPointer(thesis, before);
            return Task.CompletedTask;
        }
    }

    public Task<bool> TryStampEntryAsync(VersionRef thesis, StampedEntry entry, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.Entries.TryAdd(thesis, entry));
        }
    }

    public Task<VersionRef?> FindClaimVersionAsync(QxId thesisId, QxId claimId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult<VersionRef?>(_db.ClaimVersions.TryGetValue((thesisId, claimId), out int version) ? new VersionRef(thesisId, version) : null);
        }
    }

    public Task<StampedEntry?> GetEntryAsync(VersionRef thesis, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.Entries.GetValueOrDefault(thesis));
        }
    }

    public Task<bool> TryBindIssuerAsync(VersionRef thesis, string issuer, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(issuer);
        lock (_db.Gate)
        {
            return Task.FromResult(_db.Issuers.TryAdd(thesis, issuer));
        }
    }

    public Task<string?> GetIssuerAsync(VersionRef thesis, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.Issuers.GetValueOrDefault(thesis));
        }
    }

    public Task<ClaimResolution> ChooseResolutionAsync(ClaimResolution resolution, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(resolution);
        if (resolution.Verdict == Verdict.Pending)
        {
            throw new ArgumentException("A pending verdict is the absence of a resolution; record only final verdicts.", nameof(resolution));
        }

        lock (_db.Gate)
        {
            _db.ChosenResolutions.TryAdd((resolution.Thesis, resolution.ClaimId), resolution);
            return Task.FromResult(_db.ChosenResolutions[(resolution.Thesis, resolution.ClaimId)]);
        }
    }

    public Task<ClaimResolution?> GetChosenResolutionAsync(VersionRef thesis, QxId claimId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.ChosenResolutions.GetValueOrDefault((thesis, claimId)));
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
            if (resolution.Verification.Level == VerificationLevel.Verified)
            {
                return Task.FromResult(_db.VerifiedResolutions.TryAdd((resolution.Thesis, resolution.ClaimId), new Listed<ClaimResolution>(resolution, _db.Clock.GetUtcNow())));
            }

            DateTimeOffset? before = Earliest(resolution.Thesis);
            bool recorded = _db.Resolutions.TryAdd((resolution.Thesis, resolution.ClaimId), resolution);
            _db.ResolutionListedAt.TryAdd((resolution.Thesis, resolution.ClaimId), _db.Clock.GetUtcNow());
            ClaimResolution kept = _db.Resolutions[(resolution.Thesis, resolution.ClaimId)];
            if (kept.Verdict == Verdict.Supported && Find(kept.Thesis.Id, kept.Thesis.Version) is { } thesis && thesis.KillCriteria.Any(k => k.Id == kept.ClaimId))
            {
                RecordTrigger(kept.Thesis, RetroTrigger.KillCriterionMet, kept.ResolvedAt);
            }

            KeepPointer(resolution.Thesis, before);
            return Task.FromResult(recorded);
        }
    }

    public Task RecordClaimCheckAsync(VersionRef thesis, ClaimCheck check, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(check);
        lock (_db.Gate)
        {
            _db.ClaimChecks[(thesis, check.ClaimId)] = check;
            return Task.CompletedTask;
        }
    }

    public Task<IReadOnlyList<ClaimCheck>> GetClaimChecksAsync(VersionRef thesis, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult<IReadOnlyList<ClaimCheck>>([.. _db.ClaimChecks.Where(c => c.Key.Thesis == thesis).Select(c => c.Value).OrderBy(c => c.ClaimId)]);
        }
    }

    public Task<IReadOnlyList<ClaimResolution>> GetResolutionsAsync(VersionRef thesis, CancellationToken cancellationToken) =>
        GetResolutionsAsOfAsync(thesis, DateTimeOffset.MaxValue, cancellationToken);

    public Task<IReadOnlyList<ClaimResolution>> GetResolutionsAsOfAsync(VersionRef thesis, DateTimeOffset at, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult<IReadOnlyList<ClaimResolution>>([.. Verdicts(at)
                .Select(r => r.Item)
                .Where(r => r.Thesis == thesis)
                .OrderBy(r => r.ClaimId)]);
        }
    }

    public async Task<ClaimResolution?> GetResolutionAsync(VersionRef thesis, QxId claimId, CancellationToken cancellationToken) =>
        (await GetResolutionsAsync(thesis, cancellationToken)).FirstOrDefault(r => r.ClaimId == claimId);

    public Task<IReadOnlyList<Listed<ClaimResolution>>> GetResolutionsFromAsync(QxId thesisId, int fromVersion, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult<IReadOnlyList<Listed<ClaimResolution>>>([.. Verdicts(DateTimeOffset.MaxValue)
                .Where(r => r.Item.Thesis.Id == thesisId && r.Item.Thesis.Version >= fromVersion)
                .OrderBy(r => r.Item.Thesis.Version)
                .ThenBy(r => r.Item.ClaimId)]);
        }
    }

    // One verdict per claim, the official one when both it and the verifiers' were decided by then. Under the gate.
    private IEnumerable<Listed<ClaimResolution>> Verdicts(DateTimeOffset at) =>
        _db.Resolutions.Select(r => new Listed<ClaimResolution>(r.Value, _db.ResolutionListedAt[r.Key]))
            .Concat(_db.VerifiedResolutions.Values)
            .Where(r => r.Item.ResolvedAt <= at)
            .GroupBy(r => (r.Item.Thesis, r.Item.ClaimId))
            .Select(g => g.MaxBy(r => r.Item.Verification.Level)!);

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

    private IEnumerable<Thesis> Latest() => _db.Theses.Values.Where(v => v.Count > 0).Select(v => WithExit(v.Values.Last().Thesis));

    private Thesis? Find(QxId thesisId, int? version)
    {
        if (!_db.Theses.TryGetValue(thesisId, out SortedDictionary<int, (Thesis Thesis, ContentHash Hash)>? versions) || versions.Count == 0)
        {
            return null;
        }

        if (version is null)
        {
            return WithExit(versions.Values.Last().Thesis);
        }

        return versions.TryGetValue(version.Value, out (Thesis Thesis, ContentHash Hash) stored) ? WithExit(stored.Thesis) : null;
    }

    // As the Azure store, from the exit's history row, which stays after the retrospective is published. Under the gate.
    private Thesis WithExit(Thesis thesis) =>
        thesis with { ClosedAt = _db.Triggers.TryGetValue((thesis.Ref, RetroTrigger.Exit), out (DateTimeOffset At, DateTimeOffset VisibleAt) exit) ? exit.At : null };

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
    private static string DueKey(DateTimeOffset owedSince, VersionRef thesis) => string.Create(
        CultureInfo.InvariantCulture, $"{owedSince.UtcTicks:D19}:{thesis.Id}:{thesis.Version:D6}");

    // The version's earliest trigger, due or not; null for an unknown version. Called under the gate.
    private DateTimeOffset? Earliest(VersionRef thesis) =>
        Find(thesis.Id, thesis.Version) is { } stored ? Owed(stored, DateTimeOffset.MaxValue)?.OwedSince : null;

    // Keeps the version's old place in the obligation order as a forwarding pointer when a trigger moved it earlier,
    // as the Azure index does. Called under the gate.
    private void KeepPointer(VersionRef thesis, DateTimeOffset? before)
    {
        if (before is { } old && Earliest(thesis) < old && !_db.Retrospectives.Values.Any(r => r.Retrospective.Thesis == thesis))
        {
            _db.ObligationPointers.Add((thesis, old));
        }
    }
}
