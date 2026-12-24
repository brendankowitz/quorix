// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Stores;

/// <summary>
/// <see cref="IThesisStore"/> over the <c>Theses</c> table (home partition per thesis) with the
/// <c>ByAgent</c> and <c>ByInstrument</c> projections.
/// </summary>
/// <remarks>
/// A version, its claims and the head are one transaction. The projection rows are written after it and
/// again on every replay, so a crash between the two is healed by the accepted-queue redelivery.
/// <c>ByAgent</c> also holds one <c>tv:</c> row per version with its expiry (<c>x</c>), the earliest
/// supported kill verdict (<c>k</c>) and the earliest exit (<c>e</c>), removed once the retrospective is
/// published, which answers <see cref="ListAwaitingRetrospectiveAsync"/> with one partition query. Each
/// trigger is also written, insert-only and after the <c>tv:</c> row shows it, as a
/// <see cref="StorageKeys.TriggerRow"/> in the thesis partition: the durable history the digest reads, whose
/// service <c>Timestamp</c> is when the trigger was first projected. Writing the history second means a
/// history row is never readable before the obligation that leads a reader to it, so its Timestamp is
/// also when the obligation first became discoverable. Then the <c>tv:</c> row flags the trigger as
/// recorded (<c>hx</c>, <c>hk</c>, <c>he</c>); a row without a flag (written before the history existed, or
/// by a projection that stopped part way) is repaired when the obligation query reads it.
/// Between the obligation and the history row, each trigger is also logged in the agent's append-only retrospective log
/// (<see cref="StorageKeys.RetrospectiveLogRow"/>, insert-only), dated at the later of the trigger time and this
/// host's clock, and the history row records that time (<c>lg</c>).
/// </remarks>
public sealed class AzureThesisStore(StorageTables tables, TimeProvider? timeProvider = null) : IThesisStore
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    /// <summary>The batch takes 100 entities: the version row, the head and at most 98 claims.</summary>
    public const int MaxClaimsPerBatch = TableBatch.MaxEntities - 2;

    private const int MaxAttempts = 8;

    private readonly StorageTables _tables = tables ?? throw new ArgumentNullException(nameof(tables));

    public async Task<WriteOutcome> PublishAsync(Thesis thesis, ContentHash hash, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(thesis);
        if (thesis.Claims.Length > MaxClaimsPerBatch)
        {
            throw new ArgumentException($"A thesis version is written in one batch of at most {MaxClaimsPerBatch} claims; it has {thesis.Claims.Length}.", nameof(thesis));
        }

        WriteOutcome outcome = await Writes.PublishVersionAsync(
            _tables.Theses,
            ThesisEntities.Version(thesis, hash),
            [.. ThesisEntities.Claims(thesis)],
            thesis.Version,
            hash,
            cancellationToken);
        if (outcome != WriteOutcome.Conflict)
        {
            await ProjectAsync(thesis, cancellationToken);
        }

        return outcome;
    }

    public Task<Thesis?> GetAsync(QxId thesisId, int? version, CancellationToken cancellationToken) =>
        ReadAsync(thesisId, version, (partitionKey, versionRow) => _tables.Theses.QueryPrefixAsync(partitionKey, versionRow, cancellationToken), cancellationToken);

    // A version has a few dozen rows at most (its claims, their verdicts and checks), which is one page. Only the pages are
    // limited: a limit on rows would return a thesis without some of its claims.
    public Task<Thesis?> GetBoundedAsync(QxId thesisId, int? version, CancellationToken cancellationToken) =>
        ReadAsync(
            thesisId,
            version,
            (partitionKey, versionRow) => _tables.Theses.TakeRangeAsync(partitionKey, versionRow, StorageKeys.PrefixEnd(versionRow), int.MaxValue, cancellationToken, TablePaging.SearchPages),
            cancellationToken);

    private async Task<Thesis?> ReadAsync(QxId thesisId, int? version, Func<string, string, Task<List<TableEntity>>> readRows, CancellationToken cancellationToken)
    {
        string partitionKey = StorageKeys.ObjectPartition(thesisId);
        if (version is null)
        {
            TableEntity? head = await _tables.Theses.GetAsync(partitionKey, StorageKeys.Head, cancellationToken);
            if (head is null)
            {
                return null;
            }

            version = ThesisEntities.HeadVersion(head);
        }

        string versionRow = StorageKeys.VersionRow(version.Value);
        List<TableEntity> rows = await readRows(partitionKey, versionRow);
        TableEntity? row = rows.Find(r => r.RowKey == versionRow);
        if (row is null)
        {
            return null;
        }

        string claimPrefix = StorageKeys.VersionRow(version.Value) + ":claim:";
        string closedRow = StorageKeys.ClosedRow(version.Value);
        return ThesisEntities.ToThesis(row, rows.Where(r => r.RowKey.StartsWith(claimPrefix, StringComparison.Ordinal))) with
        {
            ClosedAt = rows.Find(r => r.RowKey == closedRow) is { } closed ? Values.Time(closed, "t") : null,
        };
    }

    public async Task<VersionRef?> FindClaimVersionAsync(QxId thesisId, QxId claimId, CancellationToken cancellationToken)
    {
        string partition = StorageKeys.ObjectPartition(thesisId);
        if (await _tables.Theses.GetAsync(partition, StorageKeys.ClaimVersionRow(claimId), cancellationToken) is { } found)
        {
            return new VersionRef(thesisId, Values.Int(found, "v"));
        }

        // Only for a version stored before that row existed, or whose projection has not finished: the filter runs in the
        // service over every version, and a thesis has no limit on versions. So the row is added when the claim is found, and
        // each such claim costs one scan. A claim the thesis never asserted would cost one every time: callers come here
        // from the claim's own asserting edge, which is written after the version. Claim rows alone carry a claim's ID in "i".
        string filter = TableClient.CreateQueryFilter(
            $"PartitionKey eq {partition} and RowKey ge {StorageKeys.VersionRowPrefix} and RowKey lt {StorageKeys.PrefixEnd(StorageKeys.VersionRowPrefix)} and i eq {claimId.ToString()}");
        await foreach (TableEntity row in _tables.Theses.QueryAsync<TableEntity>(filter, cancellationToken: cancellationToken))
        {
            string[] key = row.RowKey.Split(':');
            if (key is [_, string version, "claim", _])
            {
                VersionRef asserting = new(thesisId, int.Parse(version, NumberStyles.None, CultureInfo.InvariantCulture));
                await _tables.Theses.TryAddAsync(ThesisEntities.ClaimVersion(asserting, claimId), cancellationToken);
                return asserting;
            }
        }

        return null;
    }

    public async Task<ContentHash?> GetHashAsync(QxId thesisId, int? version, CancellationToken cancellationToken)
    {
        string partitionKey = StorageKeys.ObjectPartition(thesisId);
        if (version is null)
        {
            TableEntity? head = await _tables.Theses.GetAsync(partitionKey, StorageKeys.Head, ["v"], cancellationToken);
            if (head is null)
            {
                return null;
            }

            version = ThesisEntities.HeadVersion(head);
        }

        return await _tables.Theses.GetAsync(partitionKey, StorageKeys.VersionRow(version.Value), ["h"], cancellationToken) is { } row
            ? Values.OptionalHash(row, "h")
            : null;
    }

    public Task<Page<Listed<Thesis>>> ListByAgentAsync(QxId agentId, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        ListLatestAsync(_tables.ByAgent, StorageKeys.ObjectPartition(agentId), limit, continuationToken, cancellationToken);

    public Task<Page<Listed<Thesis>>> ListByInstrumentAsync(InstrumentRef instrument, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        ListLatestAsync(_tables.ByInstrument, StorageKeys.InstrumentPartition(instrument), limit, continuationToken, cancellationToken);

    public async Task<Page<RetrospectiveDue>> ListAwaitingRetrospectiveAsync(QxId agentId, DateTimeOffset asOf, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        // One range of the obligation index: every version whose earliest trigger is at or before asOf. The token is
        // bound to the agent's index, not to asOf: a later asOf only extends the range past where the page stopped.
        string partition = StorageKeys.ObjectPartition(agentId);
        string before = StorageKeys.ObligationPrefix + (Values.Ticks(asOf) + 1).ToString("D19", System.Globalization.CultureInfo.InvariantCulture);
        string filter = TableClient.CreateQueryFilter($"PartitionKey eq {partition} and RowKey ge {StorageKeys.ObligationPrefix} and RowKey lt {before}");
        Page<TableEntity> page = await _tables.ByAgent.QueryFilteredPageAsync(filter, $"{partition}\n{StorageKeys.ObligationPrefix}", limit, continuationToken, cancellationToken);
        List<RetrospectiveDue> due = [];
        foreach (TableEntity index in page.Items)
        {
            VersionRef thesis = Values.Version(index, "th");
            if (await CheckObligationAsync(thesis, agentId, asOf, index, cancellationToken) is { } owed && !due.Any(d => d.Thesis == owed.Thesis))
            {
                due.Add(owed);
            }
        }

        return new Page<RetrospectiveDue>(due, page.ContinuationToken);
    }

    public async Task<RetrospectiveDue?> GetAwaitingRetrospectiveAsync(VersionRef thesis, DateTimeOffset asOf, CancellationToken cancellationToken)
    {
        TableEntity? version = await _tables.Theses.GetAsync(StorageKeys.ObjectPartition(thesis.Id), StorageKeys.VersionRow(thesis.Version), cancellationToken);
        return version is null ? null : await CheckObligationAsync(thesis, Values.Id(version, "a"), asOf, null, cancellationToken);
    }

    public async Task<Page<QxId>> ListThesisIdsAsync(int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        string filter = TableClient.CreateQueryFilter($"RowKey eq {StorageKeys.Head}");
        Page<TableEntity> page = await _tables.Theses.QueryFilteredPageAsync(filter, "theses\nhead", limit, continuationToken, cancellationToken);
        return new Page<QxId>([.. page.Items.Select(r => QxId.Parse(r.PartitionKey))], page.ContinuationToken);
    }

    public async Task<IReadOnlyList<RetrospectiveTrigger>> ListRetrospectiveTriggersAsync(QxId thesisId, int fromVersion, CancellationToken cancellationToken)
    {
        List<TableEntity> rows = await _tables.Theses.QueryRangeAsync(
            StorageKeys.ObjectPartition(thesisId),
            StorageKeys.VersionRow(Math.Max(1, fromVersion)),
            StorageKeys.PrefixEnd(StorageKeys.VersionRowPrefix),
            cancellationToken);
        List<RetrospectiveTrigger> found = [];
        foreach (TableEntity row in rows)
        {
            if (StorageKeys.TryParseTriggerRow(row.RowKey, out int version, out RetroTrigger trigger))
            {
                found.Add(new RetrospectiveTrigger(new VersionRef(thesisId, version), trigger, Values.Time(row, "t"), Values.ListedAt(row)) { LoggedAt = Values.OptionalTime(row, "lg") });
            }
        }

        return [.. found.OrderBy(t => t.Thesis.Version).ThenBy(t => t.Trigger)];
    }

    public async Task<IReadOnlyList<RetrospectiveTrigger>> ListVersionTriggersAsync(VersionRef thesis, CancellationToken cancellationToken)
    {
        // The version's trigger rows only: v:{n}:due:{trigger}.
        List<TableEntity> rows = await _tables.Theses.QueryPrefixAsync(StorageKeys.ObjectPartition(thesis.Id), StorageKeys.TriggerRowPrefix(thesis.Version), cancellationToken);
        return [.. rows
            .Select(row => StorageKeys.TryParseTriggerRow(row.RowKey, out int version, out RetroTrigger trigger) && version == thesis.Version
                ? new RetrospectiveTrigger(thesis, trigger, Values.Time(row, "t"), Values.ListedAt(row)) { LoggedAt = Values.OptionalTime(row, "lg") }
                : null)
            .OfType<RetrospectiveTrigger>()
            .OrderBy(t => t.Trigger)];
    }

    public async Task RecordExitAsync(VersionRef thesis, DateTimeOffset at, CancellationToken cancellationToken)
    {
        List<TableEntity> rows = await VersionRowsAsync(thesis, cancellationToken);
        TableEntity version = rows.Find(r => r.RowKey == StorageKeys.VersionRow(thesis.Version))
            ?? throw new ArgumentException($"Thesis version {thesis} is not stored.", nameof(thesis));
        if (rows.Exists(r => r.RowKey == StorageKeys.ReviewedRow(thesis.Version)))
        {
            return;
        }

        // The marker comes first and is never replaced: from it on the version is closed, and its time is the one the
        // obligation and the history take, whichever call finishes them.
        string partition = StorageKeys.ObjectPartition(thesis.Id);
        string closedRow = StorageKeys.ClosedRow(thesis.Version);
        TableEntity? closed = rows.Find(r => r.RowKey == closedRow);
        if (closed is null)
        {
            closed = new TableEntity(partition, closedRow) { ["t"] = Values.Ticks(at) };
            if (await _tables.Theses.TryAddAsync(closed, cancellationToken) is null)
            {
                closed = await _tables.Theses.GetAsync(partition, closedRow, cancellationToken)
                    ?? throw new InvalidOperationException($"The closed marker of {thesis} exists but could not be read.");
            }
        }

        await ProjectTriggerAsync(thesis, Values.Id(version, "a"), RetroTrigger.Exit, "e", Values.Ticks(Values.Time(closed, "t")), cancellationToken);
    }

    public async Task<bool> TryStampEntryAsync(VersionRef thesis, StampedEntry entry, CancellationToken cancellationToken) =>
        await _tables.Theses.TryAddAsync(ThesisEntities.Entry(thesis, entry), cancellationToken) is not null;

    public async Task<bool> TryBindIssuerAsync(VersionRef thesis, string issuer, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(issuer);
        return await _tables.Theses.TryAddAsync(ThesisEntities.Issuer(thesis, issuer), cancellationToken) is not null;
    }

    public async Task<string?> GetIssuerAsync(VersionRef thesis, CancellationToken cancellationToken) =>
        await _tables.Theses.GetAsync(StorageKeys.ObjectPartition(thesis.Id), StorageKeys.IssuerRow(thesis.Version), cancellationToken) is { } row
            ? ThesisEntities.ToIssuer(row)
            : null;

    public async Task<StampedEntry?> GetEntryAsync(VersionRef thesis, CancellationToken cancellationToken) =>
        await _tables.Theses.GetAsync(StorageKeys.ObjectPartition(thesis.Id), StorageKeys.EntryRow(thesis.Version), cancellationToken) is { } row
            ? ThesisEntities.ToEntry(row)
            : null;

    public async Task<ClaimResolution> ChooseResolutionAsync(ClaimResolution resolution, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(resolution);
        if (resolution.Verdict == Verdict.Pending)
        {
            throw new ArgumentException("A pending verdict is the absence of a resolution; record only final verdicts.", nameof(resolution));
        }

        TableEntity row = new(ThesisEntities.Verdict(resolution)) { RowKey = StorageKeys.ChosenRow(resolution.Thesis.Version, resolution.ClaimId) };
        return await _tables.Theses.TryAddAsync(row, cancellationToken) is not null
            ? resolution
            : await GetChosenResolutionAsync(resolution.Thesis, resolution.ClaimId, cancellationToken)
                ?? throw new InvalidOperationException($"Row {row.PartitionKey}/{row.RowKey} reported as existing but cannot be read.");
    }

    public async Task<ClaimResolution?> GetChosenResolutionAsync(VersionRef thesis, QxId claimId, CancellationToken cancellationToken) =>
        await _tables.Theses.GetAsync(StorageKeys.ObjectPartition(thesis.Id), StorageKeys.ChosenRow(thesis.Version, claimId), cancellationToken) is { } row
            ? ThesisEntities.ToResolution(row, thesis)
            : null;

    public async Task<bool> TryRecordResolutionAsync(ClaimResolution resolution, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(resolution);
        if (resolution.Verdict == Verdict.Pending)
        {
            throw new ArgumentException("A pending verdict is the absence of a resolution; record only final verdicts.", nameof(resolution));
        }

        TableEntity row = ThesisEntities.Verdict(resolution);
        bool recorded = await _tables.Theses.TryAddAsync(row, cancellationToken) is not null;
        ClaimResolution kept = recorded
            ? resolution
            : ThesisEntities.ToResolution(
                await _tables.Theses.GetAsync(row.PartitionKey, row.RowKey, cancellationToken)
                    ?? throw new InvalidOperationException($"Verdict {row.PartitionKey}/{row.RowKey} reported as existing but cannot be read."),
                resolution.Thesis);

        // Repeated on replays (recorded == false) so a crash before the projection write is healed.
        if (kept.Verdict == Verdict.Supported && kept.Verification.Level != VerificationLevel.Verified)
        {
            await ProjectKillAsync(kept, cancellationToken);
        }

        return recorded;
    }

    public Task<IReadOnlyList<ClaimResolution>> GetResolutionsAsync(VersionRef thesis, CancellationToken cancellationToken) =>
        GetResolutionsAsOfAsync(thesis, DateTimeOffset.MaxValue, cancellationToken);

    public async Task<IReadOnlyList<ClaimResolution>> GetResolutionsAsOfAsync(VersionRef thesis, DateTimeOffset at, CancellationToken cancellationToken)
    {
        List<TableEntity> rows = await _tables.Theses.QueryPrefixAsync(
            StorageKeys.ObjectPartition(thesis.Id),
            StorageKeys.VerdictPrefix(thesis.Version),
            cancellationToken);
        return [.. Effective(rows.Select(r => ThesisEntities.ToResolution(r, thesis)).Where(r => r.ResolvedAt <= at), static r => r)];
    }

    // One verdict per claim: the official one when both it and the verifiers' are stored.
    private static IEnumerable<T> Effective<T>(IEnumerable<T> verdicts, Func<T, ClaimResolution> resolution) =>
        verdicts.GroupBy(v => (resolution(v).Thesis.Version, resolution(v).ClaimId))
            .Select(g => g.MaxBy(v => resolution(v).Verification.Level)!);

    // The verdict of the highest level, as Effective picks. The first row is looked up again when only the verifiers' was
    // found, because both may have been stored between the two reads.
    public async Task<ClaimResolution?> GetResolutionAsync(VersionRef thesis, QxId claimId, CancellationToken cancellationToken)
    {
        string partition = StorageKeys.ObjectPartition(thesis.Id);
        ClaimResolution? first = await ReadAsync(StorageKeys.VerdictRow(thesis.Version, claimId));
        if (first is { Verification.Level: VerificationLevel.Official }
            || await ReadAsync(StorageKeys.VerifiedVerdictRow(thesis.Version, claimId)) is not { } verified)
        {
            return first;
        }

        first ??= await ReadAsync(StorageKeys.VerdictRow(thesis.Version, claimId));
        return first is { Verification.Level: VerificationLevel.Official } ? first : verified;

        async Task<ClaimResolution?> ReadAsync(string row) =>
            await _tables.Theses.GetAsync(partition, row, cancellationToken) is { } stored ? ThesisEntities.ToResolution(stored, thesis) : null;
    }

    public async Task RecordClaimCheckAsync(VersionRef thesis, ClaimCheck check, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(check);
        await _tables.Theses.UpsertEntityAsync(ThesisEntities.Check(thesis, check), TableUpdateMode.Replace, cancellationToken);
    }

    public async Task<IReadOnlyList<ClaimCheck>> GetClaimChecksAsync(VersionRef thesis, CancellationToken cancellationToken)
    {
        List<TableEntity> rows = await _tables.Theses.QueryPrefixAsync(StorageKeys.ObjectPartition(thesis.Id), StorageKeys.CheckRowPrefix(thesis.Version), cancellationToken);
        return [.. rows.Select(ThesisEntities.ToCheck)];
    }

    public async Task<IReadOnlyList<Listed<ClaimResolution>>> GetResolutionsFromAsync(QxId thesisId, int fromVersion, CancellationToken cancellationToken)
    {
        // Every version's rows share the thesis partition and sort by zero-padded version, so one range query
        // from the first wanted version to the end of "v:" reads just those versions; the version and claim
        // rows it also returns are skipped (a version has at most about twenty rows).
        List<TableEntity> rows = await _tables.Theses.QueryRangeAsync(
            StorageKeys.ObjectPartition(thesisId),
            StorageKeys.VersionRow(Math.Max(1, fromVersion)),
            StorageKeys.PrefixEnd(StorageKeys.VersionRowPrefix),
            cancellationToken);
        // A verdict row is insert-only (TryRecordResolutionAsync), so its service Timestamp is when it was
        // first stored.
        List<Listed<ClaimResolution>> found = [];
        foreach (TableEntity row in rows)
        {
            if (StorageKeys.TryParseVerdictRow(row.RowKey, out int version))
            {
                found.Add(new Listed<ClaimResolution>(ThesisEntities.ToResolution(row, new VersionRef(thesisId, version)), Values.ListedAt(row)));
            }
        }

        return [.. Effective(found, static l => l.Item).OrderBy(r => r.Item.Thesis.Version)];
    }

    private async Task<Page<Listed<Thesis>>> ListLatestAsync(TableClient table, string partitionKey, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<TableEntity> page = await table.QueryPageAsync(partitionKey, StorageKeys.ThesisListPrefix, limit, continuationToken, cancellationToken);
        Listed<Thesis>?[] theses = await Task.WhenAll(page.Items.Select(async r =>
            await GetAsync(Values.Id(r, "i"), null, cancellationToken) is { } thesis ? new Listed<Thesis>(thesis, Values.ListedAt(r)) : null));
        return new Page<Listed<Thesis>>([.. theses.OfType<Listed<Thesis>>()], page.ContinuationToken);
    }

    private async Task ProjectAsync(Thesis thesis, CancellationToken cancellationToken)
    {
        string agent = StorageKeys.ObjectPartition(thesis.AgentId);
        TableEntity agentRow = new(agent, StorageKeys.ThesisListRow(thesis.Id)) { ["i"] = thesis.Id.ToString() };
        TableEntity instrumentRow = InstrumentListing(thesis);

        // Insert-if-absent: each listing row's service Timestamp is the thesis's ListedAt, which a revision
        // or a replay must not move (the digest orders by it).
        await Task.WhenAll(
            _tables.Theses.SubmitTransactionAsync([.. ThesisEntities.ClaimVersions(thesis).Select(r => new TableTransactionAction(TableTransactionActionType.UpsertReplace, r))], cancellationToken),
            _tables.ByAgent.TryAddAsync(agentRow, cancellationToken),
            ListOnInstrumentAsync(thesis, instrumentRow, cancellationToken));
        if (!await IsReviewedAsync(thesis.Ref, cancellationToken))
        {
            // Obligation, then history, then the flag (see the remarks).
            await ProjectTriggerAsync(thesis.Ref, thesis.AgentId, RetroTrigger.Expiry, "x", Values.Ticks(thesis.ExpiresAt), cancellationToken);
        }
    }

    public async Task<ListingVisibilityResult> SetInstrumentListingVisibilityAsync(Thesis thesis, bool hidden, long generation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(thesis);
        string partition = StorageKeys.InstrumentPartition(thesis.Instrument);
        string listingKey = StorageKeys.ThesisListRow(thesis.Id);
        string stateKey = StorageKeys.ListingStateRow(thesis.Id);
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            TableEntity? state = await _tables.ByInstrument.GetAsync(partition, stateKey, cancellationToken);
            TableEntity? listing = await _tables.ByInstrument.GetAsync(partition, listingKey, cancellationToken);
            if (state is not null)
            {
                long applied = state.GetInt64("g") ?? long.MinValue;
                if (generation < applied || (generation == applied && state.GetBoolean("h") != hidden))
                {
                    // Older, or the same generation read differently (agent and owner histories read at different
                    // moments): the reconciliation that sent it reads the standing again and sends a newer one.
                    return ListingVisibilityResult.Stale;
                }
            }

            // Once recorded, the first listing time on the state row is the thesis's listing time: an entry a
            // late projection inserted at a later time is rewritten with it, so a restore never moves the thesis.
            DateTimeOffset? listedAt = (state is null ? null : Values.OptionalTime(state, "lt")) ?? (listing is null ? null : Values.ListedAt(listing));
            bool entryRight = hidden
                ? listing is null
                : listing is not null && (listedAt is not { } first || Values.ListedAt(listing) == first);
            if (state is not null && entryRight && state.GetInt64("g") == generation)
            {
                return ListingVisibilityResult.Unchanged;
            }

            // The state row and the entry change together, conditional on both as read, so a concurrent decision
            // or projection makes the transaction fail and this loop decides again from what is stored. Every
            // decision records its generation, a visible one included, so an older hide arriving later is refused.
            TableEntity next = new(partition, stateKey) { ["i"] = thesis.Id.ToString(), ["h"] = hidden, ["g"] = generation };
            if (listedAt is { } kept)
            {
                next["lt"] = Values.Ticks(kept);
            }

            List<TableTransactionAction> swap =
            [
                state is null
                    ? new(TableTransactionActionType.Add, next)
                    : new(TableTransactionActionType.UpdateReplace, next, state.ETag),
            ];
            if (!entryRight)
            {
                TableEntity entry = InstrumentListing(thesis);
                if (listedAt is { } original)
                {
                    entry["lt"] = Values.Ticks(original);
                }

                swap.Add(hidden
                    ? new(TableTransactionActionType.Delete, listing!, listing!.ETag)
                    : listing is null
                        ? new(TableTransactionActionType.Add, entry)
                        : new(TableTransactionActionType.UpdateReplace, entry, listing.ETag));
            }

            if (!await _tables.ByInstrument.TrySubmitAsync(swap, cancellationToken))
            {
                continue;
            }

            // A transaction cannot require a row to be absent. A hide that read no entry may have missed a
            // projection that inserted one and checked the state before this hide landed; that projection will
            // not look again, so this hide does: an entry that appeared is removed on the next pass.
            if (hidden && listing is null && await _tables.ByInstrument.GetAsync(partition, listingKey, cancellationToken) is not null)
            {
                continue;
            }

            return ListingVisibilityResult.Applied;
        }

        throw new InvalidOperationException($"The instrument listing of thesis {thesis.Id} could not be updated after {MaxAttempts} attempts; it kept changing.");
    }

    /// <summary>
    /// Writes the instrument listing entry unless the thesis is hidden. The state is read again after the insert:
    /// a hide that ran between the first read and the insert saw no entry, so this projection removes its own entry,
    /// conditionally on the hidden state row it read. If a restore replaced that row meanwhile, the entry stays: the
    /// projection never recreates a hide that a restore removed.
    /// </summary>
    private async Task ListOnInstrumentAsync(Thesis thesis, TableEntity instrumentRow, CancellationToken cancellationToken)
    {
        string partition = instrumentRow.PartitionKey;
        string stateKey = StorageKeys.ListingStateRow(thesis.Id);
        TableEntity? before = await _tables.ByInstrument.GetAsync(partition, stateKey, cancellationToken);
        if (IsHidden(before))
        {
            return;
        }

        // A thesis listed before (a replay after a hide and a restore) keeps its first listing time.
        if (before is not null && Values.OptionalTime(before, "lt") is { } first)
        {
            instrumentRow["lt"] = Values.Ticks(first);
        }

        await _tables.ByInstrument.TryAddAsync(instrumentRow, cancellationToken);
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            TableEntity? state = await _tables.ByInstrument.GetAsync(partition, stateKey, cancellationToken);
            TableEntity? listing = await _tables.ByInstrument.GetAsync(partition, instrumentRow.RowKey, cancellationToken);
            if (!IsHidden(state) || listing is null)
            {
                return;
            }

            // Keep the entry's first listing time on the state row, for the restore.
            TableEntity kept = new(partition, stateKey) { ["lt"] = Values.Ticks(Values.OptionalTime(state!, "lt") ?? Values.ListedAt(listing)) };
            List<TableTransactionAction> cleanup =
            [
                new(TableTransactionActionType.UpdateMerge, kept, state!.ETag),
                new(TableTransactionActionType.Delete, listing, listing.ETag),
            ];
            if (await _tables.ByInstrument.TrySubmitAsync(cleanup, cancellationToken))
            {
                return;
            }
        }

        throw new InvalidOperationException($"The instrument listing of thesis {thesis.Id} kept changing while its projection checked it.");
    }

    private static bool IsHidden(TableEntity? state) => state?.GetBoolean("h") == true;

    private static TableEntity InstrumentListing(Thesis thesis) =>
        new(StorageKeys.InstrumentPartition(thesis.Instrument), StorageKeys.ThesisListRow(thesis.Id)) { ["i"] = thesis.Id.ToString() };

    /// <summary>Records the earliest supported kill verdict on the version's <c>ByAgent</c> row.</summary>
    private async Task ProjectKillAsync(ClaimResolution resolution, CancellationToken cancellationToken)
    {
        string versionKey = StorageKeys.VersionRow(resolution.Thesis.Version);
        List<TableEntity> rows = await VersionRowsAsync(resolution.Thesis, cancellationToken);
        TableEntity? version = rows.Find(r => r.RowKey == versionKey);
        bool isKill = rows.Exists(r =>
            r.RowKey.StartsWith(versionKey + ":claim:", StringComparison.Ordinal)
            && r.GetString("i") == resolution.ClaimId.ToString()
            && r.GetInt32("k") == (int)ClaimKind.Kill);
        bool reviewed = rows.Exists(r => r.RowKey == StorageKeys.ReviewedRow(resolution.Thesis.Version));
        if (version is null || !isKill || reviewed)
        {
            return;
        }

        await ProjectTriggerAsync(resolution.Thesis, Values.Id(version, "a"), RetroTrigger.KillCriterionMet, "k", Values.Ticks(resolution.ResolvedAt), cancellationToken);
    }

    /// <summary>
    /// Logs a trigger in the agent's retrospective log, then writes its history row in the thesis partition,
    /// insert-if-absent: the row's service Timestamp is when the trigger was first projected, which a replay, a repair
    /// or a later, earlier trigger time never moves, and its <c>lg</c> the time of its log entry. A trigger whose history
    /// row exists is not logged again. A crash between the entry and the row leaves an entry the next projection or
    /// repair logs again, later: a repeat, never a loss.
    /// </summary>
    private async Task RecordTriggerAsync(VersionRef thesis, QxId agentId, RetroTrigger trigger, long ticks, CancellationToken cancellationToken)
    {
        string partition = StorageKeys.ObjectPartition(thesis.Id);
        string rowKey = StorageKeys.TriggerRow(thesis.Version, trigger);
        if (await _tables.Theses.GetAsync(partition, rowKey, cancellationToken) is not null)
        {
            return;
        }

        DateTimeOffset at = new(ticks, TimeSpan.Zero);
        DateTimeOffset now = _time.GetUtcNow();
        DateTimeOffset logged = at > now ? at : now;
        await LogAsync(agentId, new RetrospectiveLogEntry(thesis, trigger, at, logged), cancellationToken);
        await _tables.Theses.TryAddAsync(new TableEntity(partition, rowKey) { ["t"] = ticks, ["lg"] = Values.Ticks(logged) }, cancellationToken);
    }

    private async Task LogAsync(QxId agentId, RetrospectiveLogEntry entry, CancellationToken cancellationToken) =>
        await _tables.ByAgent.TryAddAsync(
            new TableEntity(StorageKeys.ObjectPartition(agentId), StorageKeys.RetrospectiveLogRow(entry.Key))
            {
                ["th"] = Values.Version(entry.Thesis),
                ["g"] = (int)entry.Trigger,
                ["t"] = Values.Ticks(entry.At),
            },
            cancellationToken);

    public async Task<Page<RetrospectiveLogEntry>> ListRetrospectiveLogAsync(QxId agentId, string fromKey, DateTimeOffset through, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        string partition = StorageKeys.ObjectPartition(agentId);
        ArgumentNullException.ThrowIfNull(fromKey);
        string first = StorageKeys.RetrospectiveLogRow(fromKey);
        string past = StorageKeys.RetrospectiveLogRow(RetrospectiveLogEntry.KeyAfter(through));
        string filter = TableClient.CreateQueryFilter($"PartitionKey eq {partition} and RowKey ge {first} and RowKey lt {past}");
        Page<TableEntity> page = await _tables.ByAgent.QueryFilteredPageAsync(filter, $"{partition}\n{StorageKeys.RetrospectiveLogPrefix}", limit, continuationToken, cancellationToken);
        return new Page<RetrospectiveLogEntry>(
            [.. page.Items.Select(row => new RetrospectiveLogEntry(
                Values.Version(row, "th"),
                (RetroTrigger)(row.GetInt32("g") ?? 0),
                Values.Time(row, "t"),
                new DateTimeOffset(long.Parse(row.RowKey.AsSpan(StorageKeys.RetrospectiveLogPrefix.Length, 19), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture), TimeSpan.Zero)))],
            page.ContinuationToken);
    }

    private static string Recorded(string property) => "h" + property;

    // Obligation, then history, then the flag: the history row is never readable before the obligation.
    private async Task ProjectTriggerAsync(VersionRef thesis, QxId agentId, RetroTrigger trigger, string property, long ticks, CancellationToken cancellationToken)
    {
        await MergeEarliestAsync(thesis, agentId, property, ticks, cancellationToken);
        await RecordTriggerAsync(thesis, agentId, trigger, ticks, cancellationToken);
        await MarkRecordedAsync(StorageKeys.ObjectPartition(agentId), StorageKeys.ThesisVersionRow(thesis), property, cancellationToken);
    }

    // Flags a trigger's history row as written. A row deleted meanwhile (the retrospective was published) is
    // left deleted: the flag is merged only into an existing row.
    private async Task MarkRecordedAsync(string partition, string rowKey, string property, CancellationToken cancellationToken)
    {
        try
        {
            await _tables.ByAgent.UpdateEntityAsync(new TableEntity(partition, rowKey) { [Recorded(property)] = true }, Azure.ETag.All, TableUpdateMode.Merge, cancellationToken);
        }
        catch (Azure.RequestFailedException exception) when (exception.Status == 404)
        {
        }
    }

    // The triggers on an obligation row whose history row is not known to be written.
    private static IEnumerable<(RetroTrigger Trigger, string Property, long Ticks)> Unrecorded(TableEntity row)
    {
        foreach ((RetroTrigger trigger, string property) in new[] { (RetroTrigger.Expiry, "x"), (RetroTrigger.KillCriterionMet, "k"), (RetroTrigger.Exit, "e") })
        {
            if (row.GetInt64(property) is { } ticks && row.GetBoolean(Recorded(property)) != true)
            {
                yield return (trigger, property, ticks);
            }
        }
    }

    /// <summary>
    /// Sets a trigger time on the version's <c>ByAgent</c> row, keeping the earliest time under concurrent
    /// writers, and adds its obligation index row at the new earliest time in the same transaction, keeping the old
    /// index row as a forwarding pointer until the version is reviewed. It never sets the recorded flag:
    /// that follows the history row (<see cref="MarkRecordedAsync"/>).
    /// </summary>
    private async Task MergeEarliestAsync(VersionRef thesis, QxId agentId, string property, long ticks, CancellationToken cancellationToken)
    {
        string agent = StorageKeys.ObjectPartition(agentId);
        string rowKey = StorageKeys.ThesisVersionRow(thesis);
        for (int attempt = 1; ; attempt++)
        {
            TableEntity? row = await _tables.ByAgent.GetAsync(agent, rowKey, cancellationToken);
            if (row?.GetInt64(property) <= ticks)
            {
                return;
            }

            TableEntity update = new(agent, rowKey) { ["th"] = Values.Version(thesis), [property] = ticks };
            long? before = row is null ? null : ObligationIndex.Earliest(row);
            long after = Math.Min(before ?? long.MaxValue, ticks);
            List<TableTransactionAction> actions =
            [
                row is null
                    ? new TableTransactionAction(TableTransactionActionType.Add, update)
                    : new TableTransactionAction(TableTransactionActionType.UpdateMerge, update, row.ETag),
                new(TableTransactionActionType.UpsertReplace, ObligationIndex.Row(agent, after, thesis)),
            ];

            // A row at an earlier key is added and the old one kept, as a forwarding pointer: a listing whose cursor
            // already passed the new key still meets the version at the old one. One pointer per move, removed once the
            // version is reviewed.
            if (await _tables.ByAgent.TrySubmitAsync(actions, cancellationToken))
            {
                return;
            }

            if (attempt >= MaxAttempts)
            {
                throw new InvalidOperationException($"The obligation row of {thesis} kept changing; the projection is retried on redelivery.");
            }

            // The row changed under us; re-read and keep the earliest time.
        }
    }

    /// <summary>
    /// Reads one version's obligation through its <c>ByAgent</c> row and repairs what a crash or a race left behind:
    /// a row of a reviewed version (a projection racing the retrospective re-created it after
    /// <c>MarkReviewed</c> removed it: the immutable reviewed marker in the thesis partition is the truth) is removed
    /// with its index row; a trigger without its history row gets one (visible from this repair on); and the <paramref name="index"/> row it was found through, when that is stale, is removed
    /// (the version is listed through its current one). Returns the earliest trigger due at <paramref name="asOf"/>, or null.
    /// </summary>
    private async Task<RetrospectiveDue?> CheckObligationAsync(VersionRef thesis, QxId agentId, DateTimeOffset asOf, TableEntity? index, CancellationToken cancellationToken)
    {
        string agent = StorageKeys.ObjectPartition(agentId);
        string rowKey = StorageKeys.ThesisVersionRow(thesis);
        TableEntity? row = await _tables.ByAgent.GetAsync(agent, rowKey, cancellationToken);
        if (row is null)
        {
            // A crash between MarkReviewed's two deletions can leave an index row without its obligation row. An absent
            // row may also be a projection not landed yet, which writes both rows: only the immutable reviewed marker
            // says the version owes nothing, so a stray is removed only once it exists, and only the index row this
            // check was listed through (one key, never a scan). A point read of a reviewed version, the common case,
            // leaves strays to the listing that meets them.
            if (index is not null && await IsReviewedAsync(thesis, cancellationToken))
            {
                await _tables.ByAgent.DeleteIfUnchangedAsync(index, cancellationToken);
            }

            return null;
        }

        if (await IsReviewedAsync(thesis, cancellationToken))
        {
            await ObligationIndex.RemoveAsync(_tables.ByAgent, row, cancellationToken);
            if (index is not null)
            {
                // A forwarding pointer of the reviewed version, removed like any stray index row.
                await _tables.ByAgent.DeleteIfUnchangedAsync(index, cancellationToken);
            }

            return null;
        }

        foreach ((RetroTrigger trigger, string property, long ticks) in Unrecorded(row))
        {
            await RecordTriggerAsync(thesis, agentId, trigger, ticks, cancellationToken);
            await MarkRecordedAsync(row.PartitionKey, row.RowKey, property, cancellationToken);
        }

        // An index row at another key than the version's earliest trigger is a forwarding pointer, the row a late trigger
        // left at the old key when it added one at an earlier key. Any reader's scan may have passed the new key before it
        // was written, so the version is listed here too, with its current obligation, and the pointer is kept for the
        // next reader until the version is reviewed (then the listing that meets it removes it, as any stray). A reader
        // that met the version at both keys sees it twice, never not at all: once more per move.
        List<RetrospectiveDue> triggers = [];
        AddTrigger(triggers, thesis, RetroTrigger.Expiry, Values.OptionalTime(row, "x"), asOf);
        AddTrigger(triggers, thesis, RetroTrigger.KillCriterionMet, Values.OptionalTime(row, "k"), asOf);
        AddTrigger(triggers, thesis, RetroTrigger.Exit, Values.OptionalTime(row, "e"), asOf);
        return triggers.Count > 0 ? triggers.OrderBy(t => t.OwedSince).ThenBy(t => t.Trigger).First() : null;
    }

    private Task<List<TableEntity>> VersionRowsAsync(VersionRef thesis, CancellationToken cancellationToken) =>
        _tables.Theses.QueryPrefixAsync(StorageKeys.ObjectPartition(thesis.Id), StorageKeys.VersionRow(thesis.Version), cancellationToken);

    private async Task<bool> IsReviewedAsync(VersionRef thesis, CancellationToken cancellationToken) =>
        await _tables.Theses.GetAsync(StorageKeys.ObjectPartition(thesis.Id), StorageKeys.ReviewedRow(thesis.Version), cancellationToken) is not null;

    private static void AddTrigger(List<RetrospectiveDue> triggers, VersionRef thesis, RetroTrigger trigger, DateTimeOffset? at, DateTimeOffset asOf)
    {
        if (at is { } owedSince && owedSince <= asOf)
        {
            triggers.Add(new RetrospectiveDue(thesis, trigger, owedSince));
        }
    }
}
