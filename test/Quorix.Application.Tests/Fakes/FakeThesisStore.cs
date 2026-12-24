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
    private readonly Dictionary<QxId, DateTimeOffset> _listedAt = [];
    private int _versionReads;
    private readonly Dictionary<VersionRef, (Thesis Thesis, ContentHash Hash)> _versions = [];
    private readonly Dictionary<VersionRef, StampedEntry> _entries = [];
    private readonly Dictionary<QxId, ClaimResolution> _resolutions = [];
    private readonly Dictionary<(VersionRef Thesis, QxId Claim), ClaimCheck> _checks = [];
    private readonly Dictionary<VersionRef, DateTimeOffset> _exits = [];

    /// <summary>
    /// Retrospectives owed, set by tests (the real store derives them from expiries, kills and exits).
    /// Exits recorded through <see cref="RecordExitAsync"/> are owed as well, as in the real store.
    /// </summary>
    public List<RetrospectiveDue> Owed { get; } = [];

    /// <summary>
    /// The durable trigger history, set by tests (the real stores write it as triggers are projected).
    /// Exits recorded through <see cref="RecordExitAsync"/> are added, visible from <see cref="Clock"/>'s time.
    /// </summary>
    public List<RetrospectiveTrigger> Triggers { get; } = [];

    /// <summary>Makes a version owe a retrospective and records its trigger in the history, visible from <paramref name="visibleAt"/>.</summary>
    public void Owe(RetrospectiveDue due, DateTimeOffset visibleAt)
    {
        lock (_gate)
        {
            Owed.Add(due);
            Triggers.Add(new RetrospectiveTrigger(due.Thesis, due.Trigger, due.OwedSince, visibleAt));
        }
    }

    public Task<VersionRef?> FindClaimVersionAsync(QxId thesisId, QxId claimId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_versions.Values
                .Where(v => v.Thesis.Id == thesisId && v.Thesis.Claims.Any(c => c.Id == claimId))
                .Select(v => (VersionRef?)v.Thesis.Ref)
                .FirstOrDefault());
        }
    }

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
            _listedAt.TryAdd(thesis.Id, Clock.GetUtcNow());
            return Task.FromResult(WriteOutcome.Created);
        }
    }

    /// <summary>How many reads named a version, so tests can bound the work a read does.</summary>
    public int VersionReads => Volatile.Read(ref _versionReads);

    /// <summary>How many home reads ran, of a named version or the latest.</summary>
    public int HomeReads => Volatile.Read(ref _homeReads);

    private int _homeReads;

    /// <summary>When set and true for a thesis, reading it fails as a malformed stored thesis would.</summary>
    public Func<QxId, bool>? FailReadingThesis { get; set; }

    /// <summary>The theses whose latest version does not read while earlier ones do.</summary>
    public Func<QxId, bool>? FailReadingHead { get; set; }

    /// <summary>The theses whose row for the latest version is gone while their versions are still stored.</summary>
    public Func<QxId, bool>? HeadLost { get; set; }

    /// <summary>The versions whose row is gone while others of their thesis are still stored.</summary>
    public Func<VersionRef, bool>? VersionLost { get; set; }

    /// <summary>The versions that do not read while others of their thesis do.</summary>
    public Func<VersionRef, bool>? FailReadingVersion { get; set; }

    /// <summary>When set, every read of a thesis fails with this exception.</summary>
    public Exception? FailReadingWith { get; set; }

    public Task<Thesis?> GetAsync(QxId thesisId, int? version, CancellationToken cancellationToken)
    {
        if (FailReadingWith is { } failure)
        {
            throw failure;
        }

        if (FailReadingThesis?.Invoke(thesisId) == true || (version is null && FailReadingHead?.Invoke(thesisId) == true))
        {
            throw new InvalidDataException($"Thesis {thesisId} does not read.");
        }

        Interlocked.Increment(ref _homeReads);
        if (version is null && HeadLost?.Invoke(thesisId) == true)
        {
            return Task.FromResult<Thesis?>(null);
        }

        if (version is not null)
        {
            Interlocked.Increment(ref _versionReads);
            VersionRef asked = new(thesisId, version.Value);
            if (FailReadingVersion?.Invoke(asked) == true)
            {
                throw new InvalidDataException($"Version {version} of thesis {thesisId} does not read.");
            }

            if (VersionLost?.Invoke(asked) == true)
            {
                return Task.FromResult<Thesis?>(null);
            }
        }

        lock (_gate)
        {
            IEnumerable<Thesis> versions = _versions.Values.Select(v => WithExit(v.Thesis)).Where(t => t.Id == thesisId);
            return Task.FromResult(version is { } v ? versions.FirstOrDefault(t => t.Version == v) : versions.MaxBy(t => t.Version));
        }
    }

    /// <summary>How many home reads were the bounded one of an anonymous read; <see cref="HomeReads"/> counts them too.</summary>
    public int BoundedReads => Volatile.Read(ref _boundedReads);

    private int _boundedReads;

    public Task<Thesis?> GetBoundedAsync(QxId thesisId, int? version, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _boundedReads);
        return GetAsync(thesisId, version, cancellationToken);
    }

    public Task<ContentHash?> GetHashAsync(QxId thesisId, int? version, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            IEnumerable<(Thesis Thesis, ContentHash Hash)> versions = _versions.Values.Where(v => v.Thesis.Id == thesisId);
            (Thesis Thesis, ContentHash Hash)? stored = version is { } v
                ? versions.Where(item => item.Thesis.Version == v).Select(item => ((Thesis, ContentHash)?)item).FirstOrDefault()
                : versions.OrderBy(item => item.Thesis.Version).Select(item => ((Thesis, ContentHash)?)item).LastOrDefault();
            return Task.FromResult(stored?.Hash);
        }
    }

    /// <summary>The clock that stamps a thesis's listing entry, on its first published version.</summary>
    public TimeProvider Clock { get; set; } = TimeProvider.System;

    /// <summary>Drops a thesis's agent listing entry, as a projection that stopped before writing it.</summary>
    public void LoseAgentListing(QxId thesisId)
    {
        lock (_gate)
        {
            _agentListingLost.Add(thesisId);
        }
    }

    /// <summary>Writes a lost agent listing entry now, as a replay repairing it: listed from <see cref="Clock"/>'s time.</summary>
    public void RepairAgentListing(QxId thesisId)
    {
        lock (_gate)
        {
            _agentListingLost.Remove(thesisId);
            _agentListedAt[thesisId] = Clock.GetUtcNow();
        }
    }

    public Task<Page<Listed<Thesis>>> ListByAgentAsync(QxId agentId, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (agentId == UnlistableAuthor)
            {
                throw new InvalidDataException("Private text of a stored row.");
            }

            Page<Listed<Thesis>> page = Paged([.. Latest().Where(t => t.AgentId == agentId && !_agentListingLost.Contains(t.Id))], limit, continuationToken);
            return Task.FromResult(page with
            {
                Items = [.. page.Items.Select(l => _agentListedAt.TryGetValue(l.Item.Id, out DateTimeOffset at) ? l with { ListedAt = at } : l)],
            });
        }
    }

    /// <summary>The agent whose theses cannot be listed, as when a row of the list does not read.</summary>
    public QxId? UnlistableAuthor { get; set; }

    private readonly HashSet<QxId> _agentListingLost = [];
    private readonly Dictionary<QxId, DateTimeOffset> _agentListedAt = [];

    /// <summary>When set, instrument listings throw it, as a store refusing a page token or failing on a stored row would.</summary>
    public Exception? ListingFault { get; set; }

    /// <summary>Runs once after the next instrument listing is read, as a write landing between the listing and what follows it.</summary>
    public Action? AfterNextListing { get; set; }

    public Task<Page<Listed<Thesis>>> ListByInstrumentAsync(InstrumentRef instrument, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        if (ListingFault is { } fault)
        {
            return Task.FromException<Page<Listed<Thesis>>>(fault);
        }

        Page<Listed<Thesis>> page = Paged([.. Latest().Where(t => t.Instrument == instrument && !IsHidden(t.Id))], limit, continuationToken);
        Action? after = AfterNextListing;
        AfterNextListing = null;
        after?.Invoke();
        return Task.FromResult(page);
    }

    private readonly Dictionary<QxId, (bool Hidden, long Generation)> _listingVisibility = [];

    /// <summary>The theses hidden from their instrument listing.</summary>
    public IReadOnlyCollection<QxId> HiddenFromInstrument { get { lock (_gate) { return [.. _listingVisibility.Where(v => v.Value.Hidden).Select(v => v.Key)]; } } }

    /// <summary>Loses every listing decision, as a store whose state rows were lost; every thesis is listed again.</summary>
    public void ForgetListingVisibility()
    {
        lock (_gate)
        {
            _listingVisibility.Clear();
        }
    }

    /// <summary>Decisions refused as stale so far.</summary>
    public int StaleListingDecisions { get; private set; }

    private bool IsHidden(QxId thesisId)
    {
        lock (_gate)
        {
            return _listingVisibility.TryGetValue(thesisId, out (bool Hidden, long Generation) state) && state.Hidden;
        }
    }

    /// <summary>Runs once before the next listing decision is written, as a change landing in the middle of a reconciliation.</summary>
    public Func<Task>? BeforeNextListingDecision { get; set; }

    public async Task<ListingVisibilityResult> SetInstrumentListingVisibilityAsync(Thesis thesis, bool hidden, long generation, CancellationToken cancellationToken)
    {
        Func<Task>? before = BeforeNextListingDecision;
        BeforeNextListingDecision = null;
        if (before is not null)
        {
            await before();
        }

        lock (_gate)
        {
            // As the stores do: every decision records its generation, and one older than the applied decision, or
            // of the same generation but deciding differently, is refused.
            bool known = _listingVisibility.TryGetValue(thesis.Id, out (bool Hidden, long Generation) applied);
            if (known && (generation < applied.Generation || (generation == applied.Generation && hidden != applied.Hidden)))
            {
                StaleListingDecisions++;
                return ListingVisibilityResult.Stale;
            }

            if (known && applied == (hidden, generation))
            {
                return ListingVisibilityResult.Unchanged;
            }

            _listingVisibility[thesis.Id] = (hidden, generation);
            return ListingVisibilityResult.Applied;
        }
    }

    // Newest thesis first, as the stores key their listings; the token is the offset of the next page.
    private Page<Listed<Thesis>> Paged(List<Thesis> matches, int limit, string? continuationToken)
    {
        int offset = continuationToken is null ? 0 : int.Parse(continuationToken, System.Globalization.CultureInfo.InvariantCulture);
        string? next = offset + limit < matches.Count ? (offset + limit).ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
        return new Page<Listed<Thesis>>([.. matches.OrderByDescending(t => t.Id).Skip(offset).Take(limit).Select(ListedOf)], next);
    }

    private Listed<Thesis> ListedOf(Thesis thesis)
    {
        lock (_gate)
        {
            return new Listed<Thesis>(thesis, _listedAt[thesis.Id]);
        }
    }

    public Task<Page<RetrospectiveDue>> ListAwaitingRetrospectiveAsync(QxId agentId, DateTimeOffset asOf, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            IEnumerable<RetrospectiveDue> owed = Owed.Concat(_exits.Select(e => new RetrospectiveDue(e.Key, RetroTrigger.Exit, e.Value)))
                .Where(d => d.OwedSince <= asOf && _versions.TryGetValue(d.Thesis, out (Thesis Thesis, ContentHash Hash) v) && v.Thesis.AgentId == agentId)
                .GroupBy(d => d.Thesis)
                .Select(g => g.MinBy(d => d.OwedSince)!);
            return Task.FromResult(FakePaging.Read(owed.Select(d => (Key(d.OwedSince, d.Thesis), d)), limit, continuationToken));
        }
    }

    public async Task<RetrospectiveDue?> GetAwaitingRetrospectiveAsync(VersionRef thesis, DateTimeOffset asOf, CancellationToken cancellationToken)
    {
        Thesis? stored = await GetAsync(thesis.Id, thesis.Version, cancellationToken);
        if (stored is null)
        {
            return null;
        }

        Page<RetrospectiveDue> all = await ListAwaitingRetrospectiveAsync(stored.AgentId, asOf, int.MaxValue, null, cancellationToken);
        return all.Items.FirstOrDefault(d => d.Thesis == thesis);
    }

    /// <summary>When positive, the next that many thesis ID pages come back empty with a token that resumes where they began.</summary>
    public int EmptyIdPages { get; set; }

    /// <summary>How many thesis ID pages were read.</summary>
    public int IdPageReads { get; private set; }

    public Task<Page<QxId>> ListThesisIdsAsync(int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            IdPageReads++;
            if (EmptyIdPages > 0)
            {
                EmptyIdPages--;
                return Task.FromResult(new Page<QxId>([], EmptyPageToken + continuationToken));
            }

            while (continuationToken?.StartsWith(EmptyPageToken, StringComparison.Ordinal) == true)
            {
                continuationToken = continuationToken[EmptyPageToken.Length..] is { Length: > 0 } resumed ? resumed : null;
            }

            return Task.FromResult(FakePaging.Read(_versions.Keys.Select(v => v.Id).Distinct().Select(id => (id.ToString(), id)), limit, continuationToken));
        }
    }

    private static string Key(DateTimeOffset at, VersionRef thesis) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{at.UtcTicks:D19}:{thesis.Id}:{thesis.Version:D6}");

    /// <summary>How many trigger-history reads have been made.</summary>
    public int TriggerReads => Volatile.Read(ref _triggerReads);

    private int _triggerReads;

    public async Task<IReadOnlyList<RetrospectiveTrigger>> ListVersionTriggersAsync(VersionRef thesis, CancellationToken cancellationToken) =>
        [.. (await ListRetrospectiveTriggersAsync(thesis.Id, thesis.Version, cancellationToken)).Where(t => t.Thesis == thesis)];

    public Task<IReadOnlyList<RetrospectiveTrigger>> ListRetrospectiveTriggersAsync(QxId thesisId, int fromVersion, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _triggerReads);
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<RetrospectiveTrigger>>([.. Triggers
                .Where(t => t.Thesis.Id == thesisId && t.Thesis.Version >= fromVersion)
                .GroupBy(t => (t.Thesis, t.Trigger))
                .Select(g => g.First())
                .OrderBy(t => t.Thesis.Version)
                .ThenBy(t => t.Trigger)]);
        }
    }

    /// <summary>The retrospective log, from <see cref="Triggers"/>: one entry per trigger, at <see cref="RetrospectiveTrigger.Logged"/>.</summary>
    /// <summary>
    /// When positive, the next that many <see cref="ListRetrospectiveLogAsync"/> pages come back empty with a token that
    /// resumes where the empty page began, as a service page cut short by a partition boundary or a timeout does.
    /// </summary>
    public int EmptyLogPages { get; set; }

    private const string EmptyPageToken = "empty:";

    /// <summary>
    /// When positive, a read of the log from its start answers that many empty pages in a row, each with a token to the
    /// next, every time it is read from the start: a stretch of the log the service always pages through empty.
    /// </summary>
    public int EmptyLogRun { get; set; }

    private const string EmptyRunToken = "run:";

    public Task<Page<RetrospectiveLogEntry>> ListRetrospectiveLogAsync(QxId agentId, string fromKey, DateTimeOffset through, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (EmptyLogPages > 0)
            {
                EmptyLogPages--;
                return Task.FromResult(new Page<RetrospectiveLogEntry>([], EmptyPageToken + continuationToken));
            }

            if (continuationToken is { Length: > 0 } given && !char.IsAsciiDigit(given[0])
                && !given.StartsWith(EmptyRunToken, StringComparison.Ordinal) && !given.StartsWith(EmptyPageToken, StringComparison.Ordinal))
            {
                // A token this list never returned (a log key starts with its time), refused as a store refuses one.
                throw new ArgumentException("The continuation token is not one this list returned.", nameof(continuationToken));
            }

            int run = continuationToken is null ? 0
                : continuationToken.StartsWith(EmptyRunToken, StringComparison.Ordinal) ? int.Parse(continuationToken[EmptyRunToken.Length..], System.Globalization.CultureInfo.InvariantCulture)
                : EmptyLogRun;
            if (run < EmptyLogRun)
            {
                return Task.FromResult(new Page<RetrospectiveLogEntry>([], EmptyRunToken + (run + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }

            if (continuationToken?.StartsWith(EmptyRunToken, StringComparison.Ordinal) == true)
            {
                continuationToken = null;
            }

            while (continuationToken?.StartsWith(EmptyPageToken, StringComparison.Ordinal) == true)
            {
                continuationToken = continuationToken[EmptyPageToken.Length..] is { Length: > 0 } resumed ? resumed : null;
            }

            string first = fromKey;
            string past = RetrospectiveLogEntry.KeyAfter(through);
            IEnumerable<(string, RetrospectiveLogEntry)> entries = Triggers
                .GroupBy(t => (t.Thesis, t.Trigger))
                .Select(g => g.First())
                .Where(t => _versions.Keys.Any(v => v.Id == t.Thesis.Id && _versions[v].Thesis.AgentId == agentId))
                .Select(t => new RetrospectiveLogEntry(t.Thesis, t.Trigger, t.At, t.Logged))
                .Select(e => (e.Key, e))
                .Where(e => string.CompareOrdinal(e.Key, first) >= 0 && string.CompareOrdinal(e.Key, past) < 0);
            return Task.FromResult(FakePaging.Read(entries, limit, continuationToken));
        }
    }

    /// <summary>When positive, the next that many <see cref="RepairRetrospectiveLogAsync"/> calls fail, as a repair exhausting its retries does.</summary>
    public int FailNextLogRepairs { get; set; }

    public Task RepairRetrospectiveLogAsync(VersionRef thesis, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (FailNextLogRepairs > 0)
            {
                FailNextLogRepairs--;
                throw new InvalidOperationException("The retrospective log repair exhausted its retries.");
            }
        }

        return Task.CompletedTask;
    }

    public Task<bool> TryStampEntryAsync(VersionRef thesis, StampedEntry entry, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_entries.TryAdd(thesis, entry));
        }
    }

    /// <summary>How many entry reads were made.</summary>
    public int EntryReads { get; private set; }

    public Task<StampedEntry?> GetEntryAsync(VersionRef thesis, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            EntryReads++;
            return Task.FromResult(_entries.GetValueOrDefault(thesis));
        }
    }

    private readonly Dictionary<VersionRef, string> _issuers = [];

    public Task<bool> TryBindIssuerAsync(VersionRef thesis, string issuer, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_issuers.TryAdd(thesis, issuer));
        }
    }

    public Task<string?> GetIssuerAsync(VersionRef thesis, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_issuers.GetValueOrDefault(thesis));
        }
    }

    /// <summary>When set and true for a verdict, recording it fails as malformed stored data would.</summary>
    public Func<ClaimResolution, bool>? FailRecording { get; set; }

    /// <summary>When set and returning an exception for a verdict, recording it throws that, as a storage fault would.</summary>
    public Func<ClaimResolution, Exception?>? RecordingFault { get; set; }

    /// <summary>When set, the next verdict is stored and its caller then stopped, as by a crash.</summary>
    public bool StopsAfterRecording { get; set; }

    private readonly Dictionary<(VersionRef Thesis, QxId Claim), ClaimResolution> _chosen = [];

    public Task<ClaimResolution> ChooseResolutionAsync(ClaimResolution resolution, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _chosen.TryAdd((resolution.Thesis, resolution.ClaimId), resolution);
            return Task.FromResult(_chosen[(resolution.Thesis, resolution.ClaimId)]);
        }
    }

    public Task<ClaimResolution?> GetChosenResolutionAsync(VersionRef thesis, QxId claimId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_chosen.GetValueOrDefault((thesis, claimId)));
        }
    }

    public Task<bool> TryRecordResolutionAsync(ClaimResolution resolution, CancellationToken cancellationToken)
    {
        if (FailRecording?.Invoke(resolution) == true)
        {
            throw new InvalidDataException($"The verdict row for claim {resolution.ClaimId} does not read.");
        }

        if (RecordingFault?.Invoke(resolution) is { } fault)
        {
            throw fault;
        }

        lock (_gate)
        {
            if (resolution.Verification.Level == VerificationLevel.Verified)
            {
                return Task.FromResult(_verified.TryAdd(resolution.ClaimId, new Listed<ClaimResolution>(resolution, Clock.GetUtcNow())));
            }

            _resolutionListedAt.TryAdd(resolution.ClaimId, Clock.GetUtcNow());
            bool recorded = _resolutions.TryAdd(resolution.ClaimId, resolution);
            ClaimResolution kept = _resolutions[resolution.ClaimId];

            // As the real stores, repeated on a replay so a crash before the projection is healed.
            if (ProjectKills
                && kept.Verdict == Verdict.Supported
                && _versions.TryGetValue(kept.Thesis, out (Thesis Thesis, ContentHash Hash) version)
                && version.Thesis.KillCriteria.Any(k => k.Id == kept.ClaimId)
                && !Triggers.Any(t => t.Thesis == kept.Thesis && t.Trigger == RetroTrigger.KillCriterionMet))
            {
                Triggers.Add(new RetrospectiveTrigger(kept.Thesis, RetroTrigger.KillCriterionMet, kept.ResolvedAt, Clock.GetUtcNow()));
            }

            if (StopsAfterRecording)
            {
                StopsAfterRecording = false;
                throw new TimeoutException();
            }

            return Task.FromResult(recorded);
        }
    }

    /// <summary>When true, a supported kill criterion's verdict projects its trigger into <see cref="Triggers"/> as the real stores do.</summary>
    public bool ProjectKills { get; set; }

    /// <summary>How many verdict reads (by version or by range) have been made.</summary>
    public int ResolutionReads => Volatile.Read(ref _resolutionReads);

    private int _resolutionReads;

    // The verdicts of trusted verifiers, kept apart from the official ones as the real stores do.
    private readonly Dictionary<QxId, Listed<ClaimResolution>> _verified = [];

    private IEnumerable<Listed<ClaimResolution>> Verdicts(DateTimeOffset at) =>
        _resolutions.Values.Select(r => new Listed<ClaimResolution>(r, _resolutionListedAt[r.ClaimId]))
            .Concat(_verified.Values)
            .Where(r => r.Item.ResolvedAt <= at)
            .GroupBy(r => r.Item.ClaimId)
            .Select(g => g.MaxBy(r => r.Item.Verification.Level)!);

    // When each verdict was first recorded, by Clock; a replay never moves it.
    private readonly Dictionary<QxId, DateTimeOffset> _resolutionListedAt = [];

    public Task RecordClaimCheckAsync(VersionRef thesis, ClaimCheck check, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _checks[(thesis, check.ClaimId)] = check;
            return Task.CompletedTask;
        }
    }

    public Task<IReadOnlyList<ClaimCheck>> GetClaimChecksAsync(VersionRef thesis, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<ClaimCheck>>([.. _checks.Where(c => c.Key.Thesis == thesis).Select(c => c.Value)]);
        }
    }

    /// <summary>When set and true for a thesis version, reading its verdicts fails as a malformed stored verdict would.</summary>
    public Func<VersionRef, bool>? FailReadingResolutions { get; set; }

    public Task<IReadOnlyList<ClaimResolution>> GetResolutionsAsync(VersionRef thesis, CancellationToken cancellationToken) =>
        GetResolutionsAsOfAsync(thesis, DateTimeOffset.MaxValue, cancellationToken);

    public Task<IReadOnlyList<ClaimResolution>> GetResolutionsAsOfAsync(VersionRef thesis, DateTimeOffset at, CancellationToken cancellationToken)
    {
        IReadOnlyList<ClaimResolution> found = Resolutions(thesis, at);
        return found.Any(r => r.ClaimId == DamagedResolution)
            ? throw new InvalidDataException($"A verdict row of {thesis} does not read.")
            : Task.FromResult(found);
    }

    /// <summary>The claim whose stored verdict is lost, for reads of that claim alone.</summary>
    public QxId? LostResolution { get; set; }

    /// <summary>The claim whose stored verdict does not read; those of the version's other claims do, one by one.</summary>
    public QxId? DamagedResolution { get; set; }

    public Task<ClaimResolution?> GetResolutionAsync(VersionRef thesis, QxId claimId, CancellationToken cancellationToken)
    {
        ClaimResolution? found = claimId == LostResolution ? null : Resolutions(thesis, DateTimeOffset.MaxValue).FirstOrDefault(r => r.ClaimId == claimId);
        return found is not null && claimId == DamagedResolution
            ? throw new InvalidDataException($"The verdict row of claim {claimId} does not read.")
            : Task.FromResult(found);
    }

    private IReadOnlyList<ClaimResolution> Resolutions(VersionRef thesis, DateTimeOffset at)
    {
        if (FailReadingResolutions?.Invoke(thesis) == true)
        {
            throw new InvalidDataException($"A verdict row of {thesis} does not read.");
        }

        Interlocked.Increment(ref _resolutionReads);
        lock (_gate)
        {
            HashSet<QxId> claims = _versions.TryGetValue(thesis, out (Thesis Thesis, ContentHash Hash) v) ? [.. v.Thesis.Claims.Select(c => c.Id)] : [];
            return [.. Verdicts(at).Select(r => r.Item).Where(r => claims.Contains(r.ClaimId))];
        }
    }

    /// <summary>When set, runs once before the next <see cref="GetResolutionsFromAsync"/>, to interleave another request.</summary>
    public Func<Task>? BeforeNextResolutionsFrom { get; set; }

    public async Task<IReadOnlyList<Listed<ClaimResolution>>> GetResolutionsFromAsync(QxId thesisId, int fromVersion, CancellationToken cancellationToken)
    {
        if (BeforeNextResolutionsFrom is { } before)
        {
            BeforeNextResolutionsFrom = null;
            await before();
        }

        Interlocked.Increment(ref _resolutionReads);
        lock (_gate)
        {
            return [.. Verdicts(DateTimeOffset.MaxValue)
                .Where(r => r.Item.Thesis.Id == thesisId && r.Item.Thesis.Version >= fromVersion)
                .OrderBy(r => r.Item.Thesis.Version)];
        }
    }

    /// <summary>Runs once, right after the next exit is recorded, for a write that lands at the same moment.</summary>
    public Func<Task>? AfterNextExit { get; set; }

    public async Task RecordExitAsync(VersionRef thesis, DateTimeOffset at, CancellationToken cancellationToken)
    {
        RecordExit(thesis, at);
        if (AfterNextExit is { } after)
        {
            AfterNextExit = null;
            await after();
        }
    }

    private void RecordExit(VersionRef thesis, DateTimeOffset at)
    {
        lock (_gate)
        {
            if (!_versions.ContainsKey(thesis))
            {
                throw new ArgumentException($"No thesis version {thesis} is stored.", nameof(thesis));
            }

            _exits.TryAdd(thesis, at);
            if (!Triggers.Exists(t => t.Thesis == thesis && t.Trigger == RetroTrigger.Exit))
            {
                Triggers.Add(new RetrospectiveTrigger(thesis, RetroTrigger.Exit, at, Clock.GetUtcNow()));
            }
        }
    }

    // As the real stores: the first exit recorded, from the history. Under the gate.
    private Thesis WithExit(Thesis thesis) =>
        thesis with { ClosedAt = Triggers.Find(t => t.Thesis == thesis.Ref && t.Trigger == RetroTrigger.Exit)?.At };

    private List<Thesis> Latest()
    {
        lock (_gate)
        {
            return [.. _versions.Values.Select(v => WithExit(v.Thesis)).GroupBy(t => t.Id).Select(g => g.MaxBy(t => t.Version)!)];
        }
    }
}
