// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Attestations;
using Quorix.Application.Configuration;
using Quorix.Application.Features.ReviewTrustTier;
using Quorix.Application.Resolutions;
using Quorix.Application.Results;
using Quorix.Application.Verifiers;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Markets;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Reads each market's <c>Due</c> rows on every day before today, the days that are over (UTC), oldest first in one
/// ordered listing however far back they go, and so every claim whose deadline has passed:
/// <list type="bullet">
/// <item>a verdict already stored for it (a run that stopped after storing it) is applied again and the claim leaves the
/// schedule, before any source is asked; the verdicts are read first, before the thesis, so until a read shows none
/// the row is kept whatever fails;</item>
/// <item>otherwise the thesis version's entry reference is stamped first when a price claim needs it and the source
/// has the close;</item>
/// <item><see cref="ResolutionOutcome.Resolved"/>: records the official verdict (<see cref="ResolutionRecorder"/>),
/// reviews the author's trust tier (<see cref="ReviewTrustTier.ReviewTrustTier"/>), and removes the claim from the schedule;</item>
/// <item><see cref="ResolutionOutcome.NotYetAvailable"/>: looked at again daily (filed on today, so the first run after
/// today ends reads it) while a look can fall inside <see cref="ResolutionOptions.LateCheckDays"/> after its deadline;</item>
/// <item><see cref="ResolutionOutcome.Unavailable"/> (no enabled source covers it): looked at again every
/// <see cref="UncoveredRecheckDays"/> days, the last look inside <see cref="ResolutionOptions.LateCheckDays"/> after its
/// deadline (the one window every settlement row has; A1's 90-day window is the attestations'), so a resolver turned
/// on later still settles it. Past the window it leaves the schedule and stays unverified, which reads show;</item>
/// <item>anything that stops a claim from being decided this run (its source or its subject's data failed, its row names
/// data that does not read, its deadline cannot be mapped) also has it looked at again daily, through
/// <see cref="ResolutionOptions.LateCheckDays"/> after its deadline.</item>
/// </list>
/// A claim is filed again only on a day a run can read inside its window: a row filed on day D is read from D's end, so
/// the last look always falls before the window closes, and a claim no run could read inside it leaves the schedule.
/// After every due row, each market's watch rows (<see cref="DueClaim.Watches"/>) are read the same way: a touch kill
/// criterion an enabled price source covers is looked at daily from the day after acceptance, so it takes effect when
/// met (the spec's touch rule: met at any close before the deadline). A met one is settled supported at once, with its
/// settlement row; an unmet one records no check, is never shown as late, and is filed a day on until the day before
/// its settlement row is read, when the deadline decides it as any claim. A source turned on after acceptance adds no
/// looks: the deadline decides the criterion, still counting every close since entry; one turned off ends the looks.
/// </summary>
/// <remarks>
/// <para>
/// <b>Progress.</b> A claim is filed on the day whose end is the first at or after its deadline
/// (<see cref="DueClaim.DayEnding"/>), and the job reads only days that are over, so every row it lists is due (or, in
/// the watch listing, a look it asked for) and counts against the run's bound; no row is listed before it is due, and none is read twice in one run. Every claim a
/// run looks at leaves the days the job reads: settled, filed again on today or later (keeping its deadline,
/// <see cref="DueClaim.By"/>, so its window does not move) or dropped when its window closed. So the next run starts on
/// claims not yet looked at, and a claim that keeps failing costs one look a day and cannot starve the rest (a binding
/// row is the one exception, and only on its window's last day: see Binding). No row can
/// age out of what is read: a job down for months, or a backlog above its capacity, delays claims but loses none still
/// inside its window, and the oldest are read first; a row first read after its window closed leaves before any source
/// is asked, once a stored verdict is applied. A claim is settled at most a day after
/// its deadline (A1: official within 24 hours of the source publishing), the price of reading whole days; no current
/// source needs same-day settlement. Rows are settled one at a time, each outcome stored before the next row is read,
/// and a run asks for no page and starts no row after <see cref="ResolutionOptions.WorkTime"/>, so a run the platform
/// stops keeps all it did and the next goes on.
/// </para>
/// <para>
/// <b>Sharing the run between markets.</b> One market's backlog or slow source cannot take a run: the markets take
/// turns, one row from each in rotation, starting from a different market each hour, until the run's bound
/// (<see cref="MaxPerRun"/>, rows only), its work time or the rows run out, and a market with nothing left drops out. A
/// turn makes at most one page request, so a store answering empty pages with a continuation spends only that market's
/// turns. So the rows
/// and the time are shared alike without separate budgets, each market's oldest day first; only a total load above the
/// job's capacity makes claims wait longer, and then in every market alike. Publishing paused during a run stops it
/// before its next claim. Watch rows add one look a day per open touch kill criterion. They are listed apart and read
/// only once every market's due rows are done, so they use what is left of a run and can never crowd out a due claim: under a load above
/// capacity it is the looks that wait (a criterion met meanwhile is still seen by a later look or decided at its
/// deadline), never a settlement.
/// </para>
/// <para>
/// <b>Stored verdicts.</b> Once a claim's verdict may be stored (it is being recorded, or is being applied again), its
/// row never leaves the schedule by a window: if reading it back, applying it or reviewing the author's tier fails, the
/// row is looked at again daily whatever its age, with an error logged each time (3070), until a run finishes it. A
/// verdict counts as possibly stored from before the run reads the claim's verdicts until that read shows none.
/// An official verdict is kept (<see cref="IThesisStore.ChooseResolutionAsync"/>) before the claim is closed to
/// attestations for it, and one kept but not stored yet is replayed as a stored one is, without its source.
/// </para>
/// <para>
/// <b>Binding.</b> A thesis version with a fundamentals claim has a binding row (<see cref="DueClaim.BindsIssuer"/>)
/// on the day before its acceptance, already over, keyed apart from the claim's settlement row: the next run binds the
/// issuer the source names for the instrument then. While none is bound (the source disabled, failing, or not knowing
/// the ticker) the row is looked at again once a day, moving a day at a time like every other row, for
/// <see cref="ResolutionOptions.IssuerBindDays"/> whole UTC days after the acceptance day, then dropped (a look that
/// fails on the final day ends it; the window guards only against a reassigned ticker, so it is not counted from the
/// acceptance time and not retried hourly). The window is
/// checked against the clock just before and just after the source names the issuer, so nothing is bound once it has
/// closed, whenever the run started. It never touches the settlement row.
/// </para>
/// <para>
/// <b>Exclusion.</b> A run holds the maintenance lease the aggregates rebuild takes
/// (<see cref="IMaintenanceStore.TryHoldRebuildLeaseAsync"/>) from before its first read to its end, renewed as it
/// goes, and does nothing while publishing is paused. So two runs never overlap (one EDGAR client, under its rate
/// limit), and no verdict is counted while the rebuild clears and recounts the tallies: a rebuild cannot start while a
/// run holds the lease, and a run cannot start while the rebuild does.
/// </para>
/// <para>
/// Every step is idempotent: a verdict is insert-if-absent (the first one stored wins and is the one applied), an entry
/// is insert-if-absent, and a move adds the new row (on today or later) before removing the read one (on a day that is
/// over, so never the same row), so a run that stops between the two
/// leaves a duplicate the next run removes, never a lost claim.
/// </para>
/// <para>
/// Sources are independent services, known by their id, and one can serve several markets (EDGAR: NYSE and Nasdaq).
/// One that fails (network, time-out, a payload that is not one subject's) is not asked again this run, in any market,
/// and the claims it would settle are looked at again the next day. A payload that fails for one subject
/// (<see cref="MarketDataException.Subject"/>: one company, one series) holds back only that subject's claims this run.
/// A claim whose own data fails (<see cref="JobFailures.IsItemFailure"/>) is logged and moved, and the run goes on. A
/// failure counts as a source's only when it comes out of a call to that source; any other fault, a storage time-out or
/// network error included, stops the run and leaves the row where it is, for the next run to read again.
/// </para>
/// </remarks>
public sealed partial class ResolveDueClaimsHandler(
    IDueClaimStore due,
    IThesisStore theses,
    IMaintenanceStore maintenance,
    MarketRegistry markets,
    ClaimResolutionService resolution,
    ResolutionRecorder recorder,
    VerifierLedger verification,
    IMediator mediator,
    ResolutionOptions options,
    VerifierOptions verifierOptions,
    TimeProvider timeProvider,
    ILogger<ResolveDueClaimsHandler> logger) : IRequestHandler<ResolveDueClaims, QxResult<JobRun>>
{
    /// <summary>The most due claims one run looks at; the next run continues.</summary>
    public const int MaxPerRun = 500;

    private const int PageSize = 100;

    /// <summary>
    /// How many days apart a claim no enabled source covers is looked at again, through its late-check window: often
    /// enough that a source turned on settles it within two weeks, rarely enough that such claims take little of a run.
    /// </summary>
    public const int UncoveredRecheckDays = 14;

    public async Task<QxResult<JobRun>> HandleAsync(ResolveDueClaims request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        Run run = new(Guid.NewGuid().ToString("N"), timeProvider.GetUtcNow());
        if (!await maintenance.TryHoldRebuildLeaseAsync(run.Owner, run.Now, options.LeaseDuration, cancellationToken))
        {
            LogLeaseHeld(logger);
            return QxResult.Success(new JobRun(0, Finished: false));
        }

        try
        {
            if (await maintenance.IsPublishingPausedAsync(cancellationToken))
            {
                LogPaused(logger);
                return QxResult.Success(new JobRun(0, Finished: false));
            }

            return QxResult.Success(await RunAsync(run, cancellationToken));
        }
        catch (LeaseLostException)
        {
            LogLeaseHeld(logger);
            return QxResult.Success(new JobRun(run.Processed, Finished: false));
        }
        finally
        {
            // Best effort: a lease that is not released expires.
            await maintenance.ReleaseRebuildLeaseAsync(run.Owner, CancellationToken.None);
        }
    }

    private async Task<JobRun> RunAsync(Run run, CancellationToken cancellationToken)
    {
        string[] order = StartingOrder(markets.Codes, run.Now);
        if (order.Length == 0)
        {
            return new JobRun(0, Finished: true);
        }

        // Due rows first, by turns between markets; then, once every due row is done, the daily looks at touch kill
        // criteria before their deadlines, by turns too.
        bool finished = await TakeTurnsAsync(run, [.. order.Select(m => new Listing(m, watches: false))], cancellationToken)
            && await TakeTurnsAsync(run, [.. order.Select(m => new Listing(m, watches: true))], cancellationToken);
        return new JobRun(run.Processed, finished);
    }

    // The markets in code order, rotated by the hour of the run, so each comes first in turn on the hourly schedule.
    private static string[] StartingOrder(IReadOnlyCollection<string> codes, DateTimeOffset now)
    {
        string[] sorted = [.. codes.Order(StringComparer.Ordinal)];
        if (sorted.Length == 0)
        {
            return sorted;
        }

        int start = (int)(now.ToUnixTimeSeconds() / 3600 % sorted.Length);
        return [.. sorted[start..], .. sorted[..start]];
    }

    // The markets take turns: one row from each in rotation, until the run's bound, its work time or a publishing pause
    // stops it, or every listing runs out (a market with nothing left drops out). So rows and time are shared alike,
    // whatever one market's source costs. A turn makes at most one page request: an empty page that carries a
    // continuation spends the turn but keeps the market's listing, so a store paging through empty ranges cannot take
    // other markets' turns. The row bound counts rows only. True when every listing ran out.
    private async Task<bool> TakeTurnsAsync(Run run, List<Listing> listings, CancellationToken cancellationToken)
    {
        while (listings.Count > 0)
        {
            for (int i = 0; i < listings.Count;)
            {
                if (run.Processed == MaxPerRun)
                {
                    return false;
                }

                if (await NextRowAsync(run, listings[i], cancellationToken) is not { } row)
                {
                    if (listings[i].Done)
                    {
                        listings.RemoveAt(i);
                    }
                    else if (WorkTimeUsed(run))
                    {
                        return false;
                    }
                    else
                    {
                        i++;
                    }

                    continue;
                }

                // Read afresh before every claim: a pause set during the run stops it before the next verdict.
                if (await maintenance.IsPublishingPausedAsync(cancellationToken))
                {
                    LogPaused(logger);
                    return false;
                }

                // Last, after the page read and the pause check, which take time too: no claim starts after the work
                // time, so the rest of the time-out is kept for the claim already started.
                if (WorkTimeUsed(run))
                {
                    return false;
                }

                run.Processed++;
                await ProcessAsync(run, row, cancellationToken);
                i++;
            }
        }

        return true;
    }

    // A market's next row on a day that is over, oldest day first, in one ordered listing however far back it goes,
    // reading at most one page; null when none is left (Listing.Done), the page read was empty (a store can answer with
    // empty pages that still carry a continuation) or the work time ended before a page request. Every such row is due:
    // it is filed on the day its deadline ends (DueClaim.DayEnding). Each row's outcome is stored before the next is
    // read, so a run stopped by the platform keeps everything it did; a row moved goes to today or later, outside the
    // listing.
    private async Task<DueClaim?> NextRowAsync(Run run, Listing listing, CancellationToken cancellationToken)
    {
        if (listing.Rows.Count == 0 && !listing.Done && !WorkTimeUsed(run))
        {
            await HoldLeaseAsync(run, cancellationToken);

            // The renewal takes time too: no page request starts after the work time.
            if (WorkTimeUsed(run))
            {
                return null;
            }

            listing.Next(listing.Watches
                ? await due.ListWatchesAsync(listing.Market, run.Today, PageSize, listing.Token, cancellationToken)
                : await due.ListAsync(listing.Market, run.Today, PageSize, listing.Token, cancellationToken));
        }

        return listing.Rows.TryDequeue(out DueClaim? row) ? row : null;
    }

    private bool WorkTimeUsed(Run run) => timeProvider.GetUtcNow() - run.Now >= options.WorkTime;

    // One row, settled, moved or dropped. Each failure has one meaning: a source call that failed (SourceFailedException,
    // raised only around calls to a source) is charged to the source as a whole (not asked again this run, in any
    // market) or to one subject's data at it (that issuer's or series' rows move to tomorrow, the rest go on); the
    // row's own data failing (JobFailures.IsItemFailure) moves only that row; anything else, a storage fault or this
    // run's cancellation, stops the run and leaves the row where it is.
    private async Task ProcessAsync(Run run, DueClaim row, CancellationToken cancellationToken)
    {
        Work work = new(row);
        try
        {
            await (row.BindsIssuer ? BindIssuerAsync(run, work, cancellationToken) : ResolveAsync(run, work, cancellationToken));
        }
        catch (SourceFailedException failure)
        {
            Exception exception = failure.InnerException!;
            if (exception is MarketDataException { Subject: { } subject })
            {
                LogSubjectFailed(logger, failure.Failed.Id, subject, exception);
                run.FailedSubjects.Add((failure.Failed.Id, subject));
            }
            else
            {
                LogSourceFailed(logger, failure.Failed.Id, exception);
                run.SourceFailed.Add(failure.Failed.Id);
            }

            await DeferAsync(run, work, cancellationToken);
        }
        catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
        {
            if (work.VerdictStored)
            {
                LogVerdictNotApplied(logger, row.ClaimId, exception);
            }
            else
            {
                LogItemFailed(logger, row.ClaimId, exception);
            }

            await DeferAsync(run, work, cancellationToken);
        }
    }

    // A claim's settlement row: a stored official verdict (the trusted verifiers' does not end the search for one) is replayed first, whatever the source's state (it needs no source,
    // and the replay repairs every projection a crash part way left behind); otherwise the entry is stamped when the
    // claim needs one, the issuer is taken (bound near acceptance), and the claim is asked about and its outcome stored.
    private async Task ResolveAsync(Run run, Work work, CancellationToken cancellationToken)
    {
        DueClaim row = work.Row;

        // First of all, before anything that can fail on the thesis's own data: a verdict may be stored, or chosen and the
        // claim closed for it, until a read of the row's version shows it is not, so a failure up to that point (the read itself, a malformed verdict row)
        // keeps the row whatever its age, and a verdict inserted but not yet counted is applied once its data is fixed.
        work.VerdictStored = true;
        ClaimResolution? stored = (await theses.GetResolutionAsync(row.Thesis, row.ClaimId, cancellationToken) is { } verdict && AttestationLedger.IsOfficial(verdict) ? verdict : null)
            ?? await theses.GetChosenResolutionAsync(row.Thesis, row.ClaimId, cancellationToken);
        work.VerdictStored = stored is not null;
        (Thesis thesis, Claim claim) = await LoadAsync(row, cancellationToken);
        work.Thesis = thesis;
        if (stored is not null)
        {
            // The whole record path, not only the counts: it repeats the kill-criterion projection and the tier review
            // too, and every step is idempotent, so a verdict stored by a run that failed part way is finished here.
            await RecordAsync(work, stored, cancellationToken);
            await FinishAsync(row, cancellationToken);
            LogReplayed(logger, row.ClaimId, stored.Verdict);
            return;
        }

        // A row scheduled before rows carried the deadline takes the claim's, so a move keeps it and every window is
        // measured from it.
        work.Row = row = row with { By = claim.By };

        // A row first reached after its window closed (a job down longer than the window) leaves the schedule before any
        // source is asked, as it would have at its last look inside it: a late verdict is never scored. A verdict stored
        // for it was applied above, whatever the window.
        if (WindowClosed(row))
        {
            await KeepOrDropAsync(run, row, WindowEnds(row), cancellationToken);
            return;
        }

        markets.TryGet(thesis.Instrument.Market, out IMarketResolver? market);
        work.Source = market?.OfficialSourceFor(thesis.Instrument, claim);
        if (Blocked(run, work.Source, thesis.Instrument.ToString()))
        {
            await DeferAsync(run, work, cancellationToken);
            return;
        }

        bool needsPrices = market is not null && market.NeedsOf(claim).HasFlag(ResolutionNeeds.Prices);
        StampedEntry? entry = await theses.GetEntryAsync(thesis.Ref, cancellationToken);
        if (entry is null
            && work.Source is not null
            && needsPrices
            && await AskAsync(work.Source, () => market!.StampEntryAsync(thesis.Instrument, thesis.PublishedAt, cancellationToken), cancellationToken) is { } stamped)
        {
            // Insert-if-absent: of two runs stamping at once, the entry stored first is the one every claim uses.
            await theses.TryStampEntryAsync(thesis.Ref, new StampedEntry(stamped, work.Source.Id), cancellationToken);
            entry = await theses.GetEntryAsync(thesis.Ref, cancellationToken);
        }

        // A return measured from an entry of another source than the one that would read the closes (the market's
        // source changed, or the entry predates recording its source) is never computed: the claim is not covered,
        // as with no source, and stays unverified. A price claim compares closes alone and still settles.
        if (claim.Metric is ClaimMetrics.Return or ClaimMetrics.ExcessReturn
            && entry is not null
            && work.Source is { } current
            && !current.Supplied(entry.Source))
        {
            ClaimToResolve uncovered = new(claim, thesis.Ref, thesis.Instrument, entry.Observation, null, thesis.PublishedAt);
            await SettleOneAsync(run, work, uncovered, ClaimOutcome.Unavailable(claim.Id, thesis.Ref, $"The entry was stamped from another source than {current.Id}."), cancellationToken);
            return;
        }

        bool needsIssuer = market is not null && market.NeedsOf(claim).HasFlag(ResolutionNeeds.Fundamentals);
        string? issuer = needsIssuer ? await IssuerAsync(thesis, market!, cancellationToken) : null;
        if (issuer is not null && Blocked(run, work.Source, issuer))
        {
            await DeferAsync(run, work, cancellationToken);
            return;
        }

        // A claim due inside the bind window (the acceptance day and IssuerBindDays after it) whose issuer the source
        // does not name yet may still have one bound: it waits, looked at daily, rather than reading as uncovered, so a
        // check finding it uncovered is only ever recorded once nothing can be bound.
        if (needsIssuer && issuer is null && work.Source is not null && timeProvider.GetUtcNow() < BindWindowCloses(thesis.PublishedAt))
        {
            ClaimToResolve waiting = new(claim, thesis.Ref, thesis.Instrument, entry?.Observation, null, thesis.PublishedAt);
            await SettleOneAsync(run, work, waiting, ClaimOutcome.NotYetAvailable(claim.Id, thesis.Ref, "No issuer is bound yet, and the bind window is open."), cancellationToken);
            return;
        }

        await SettleAsync(run, work, new ClaimToResolve(claim, thesis.Ref, thesis.Instrument, entry?.Observation, issuer, thesis.PublishedAt), cancellationToken);
    }

    // A binding row: looked at once a day through the bind window, moved to tomorrow while no issuer is bound for
    // whatever reason (the source disabled, failing or not yet knowing the instrument), and taken off once one is bound
    // or the window has closed. It is a row of its own: finishing it never touches the claim's settlement row.
    private async Task BindIssuerAsync(Run run, Work work, CancellationToken cancellationToken)
    {
        (Thesis thesis, _) = await LoadAsync(work.Row, cancellationToken);
        markets.TryGet(thesis.Instrument.Market, out IMarketResolver? market);
        work.Source = market?.Fundamentals is { Enabled: true } source ? source.Source : null;
        string? issuer = await theses.GetIssuerAsync(thesis.Ref, cancellationToken);
        if (issuer is null && work.Source is not null && !Blocked(run, work.Source, subject: null))
        {
            issuer = await IssuerAsync(thesis, market!, cancellationToken);
        }

        if (issuer is null)
        {
            await DeferAsync(run, work, cancellationToken);
            return;
        }

        await due.RemoveAsync(work.Row, cancellationToken);
        LogIssuer(logger, thesis.Ref, issuer);
    }

    private async Task<(Thesis Thesis, Claim Claim)> LoadAsync(DueClaim row, CancellationToken cancellationToken)
    {
        Thesis thesis = await theses.GetAsync(row.Thesis.Id, row.Thesis.Version, cancellationToken)
            ?? throw new InvalidOperationException($"The due claim's thesis version {row.Thesis} is not stored.");
        Claim claim = thesis.Claims.FirstOrDefault(c => c.Id == row.ClaimId)
            ?? throw new InvalidOperationException($"Claim {row.ClaimId} is not part of {row.Thesis}.");
        return (thesis, claim);
    }

    // The issuer bound to the version, binding it first while the bind window (whole UTC days) is open. Null when none
    // is bound and none can be now: the market has no enabled fundamentals source, the source knows no single issuer
    // for the instrument, or the window has closed. Insert-if-absent, so of two runs binding at once the first wins.
    private async Task<string?> IssuerAsync(Thesis thesis, IMarketResolver market, CancellationToken cancellationToken)
    {
        if (await theses.GetIssuerAsync(thesis.Ref, cancellationToken) is { } bound)
        {
            return bound;
        }

        // Against the clock, not the run's start, just before and just after the source names the issuer: a run can
        // reach the row, or the source can answer, after the window closed.
        DateTimeOffset closes = BindWindowCloses(thesis.PublishedAt);
        if (timeProvider.GetUtcNow() >= closes
            || market.Fundamentals is not { Enabled: true } source
            || await AskAsync(source.Source, () => source.IdentifyAsync(thesis.Instrument, thesis.PublishedAt, cancellationToken), cancellationToken) is not { } identified
            || timeProvider.GetUtcNow() >= closes)
        {
            return null;
        }

        await theses.TryBindIssuerAsync(thesis.Ref, identified, cancellationToken);
        return await theses.GetIssuerAsync(thesis.Ref, cancellationToken);
    }

    // The end of the bind window: the start of the day IssuerBindDays whole UTC days after the acceptance day, so the
    // window is the acceptance day and IssuerBindDays days after it.
    private DateTimeOffset BindWindowCloses(DateTimeOffset acceptedAt) =>
        new(DateOnly.FromDateTime(acceptedAt.UtcDateTime).AddDays(options.IssuerBindDays + 1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

    // Whether this run already found the claim's source, or its subject at that source, failing.
    private static bool Blocked(Run run, DataSource? source, string? subject) =>
        source is not null && (run.SourceFailed.Contains(source.Id) || (subject is not null && run.FailedSubjects.Contains((source.Id, subject))));

    // Asks the source about one claim and stores the outcome. A deadline the market cannot map, or a recording that
    // fails on the claim's own data, moves the claim to tomorrow.
    private async Task SettleAsync(Run run, Work work, ClaimToResolve item, CancellationToken cancellationToken)
    {
        // The service asks a source only for a claim one covers; with none, it answers without a call.
        ResolutionBatch result = work.Source is { } source
            ? await AskAsync(source, () => resolution.ResolveAsync([item], run.Now, cancellationToken), cancellationToken)
            : await resolution.ResolveAsync([item], run.Now, cancellationToken);
        foreach (ResolutionFailure failure in result.Failures)
        {
            LogUnmappable(logger, failure.ClaimId, failure.Message);
            await DeferAsync(run, work, cancellationToken);
        }

        foreach (ClaimOutcome outcome in result.Outcomes)
        {
            await SettleOneAsync(run, work, item, outcome, cancellationToken);
        }
    }

    private async Task SettleOneAsync(Run run, Work work, ClaimToResolve item, ClaimOutcome outcome, CancellationToken cancellationToken)
    {
        DueClaim row = work.Row;
        switch (outcome.Outcome)
        {
            case ResolutionOutcome.Resolved when WindowClosed(row):
                // The source was asked inside the window but answered after it closed: a late verdict is never scored,
                // so the row leaves the schedule as at its last look (a watch row's settlement row still decides it).
                await KeepOrDropAsync(run, row, WindowEnds(row), cancellationToken);
                break;
            case ResolutionOutcome.Resolved:
                // From here the verdict may be stored, so a failure keeps the row until a run applies it.
                work.VerdictStored = true;
                await RecordAsync(work, outcome.Resolution!, cancellationToken);
                await FinishAsync(row, cancellationToken);
                LogResolved(logger, row.ClaimId, outcome.Resolution!.Verdict, outcome.Resolution.Verification.Attribution);
                break;
            case ResolutionOutcome.NotYetAvailable when row.Watches:
                // Not met yet: looked at again tomorrow, never as late and with no check recorded, until the day before
                // the settlement row is read; the deadline then decides it.
                await KeepOrDropAsync(run, row, row.Deadline, cancellationToken);
                break;
            case ResolutionOutcome.NotYetAvailable:
                await theses.RecordClaimCheckAsync(item.Thesis, new ClaimCheck(row.ClaimId, ClaimCheckResult.AwaitingData, run.Now, work.Source?.Id), cancellationToken);
                await AskVerifiersIfOverdueAsync(work, cancellationToken);
                await KeepOrDropAsync(run, row, WindowEnds(row), cancellationToken);
                break;
            case ResolutionOutcome.Unavailable when row.Watches:
                // Its source was turned off since acceptance: no more looks, and the deadline decides it as any claim.
                await due.RemoveAsync(row, cancellationToken);
                LogWatchEnded(logger, row.ClaimId);
                break;
            default:
                // No enabled source covers it: nothing a daily look can change soon, so it is looked at again every
                // UncoveredRecheckDays (a source turned on later still settles it), the last look inside its window.
                // The check is recorded only when a source was asked and does not know the instrument: with no source
                // enabled, reads already show the claim uncovered from the configuration, and one turned on shows at
                // once instead of after the next look.
                if (work.Source is not null)
                {
                    await theses.RecordClaimCheckAsync(item.Thesis, new ClaimCheck(row.ClaimId, ClaimCheckResult.NotCovered, run.Now, work.Source.Id), cancellationToken);
                }

                // Before the row moves, so a run that stops in between asks again. A source turned on later still settles it.
                await verification.RequestAsync(work.Thesis!, item.Claim, cancellationToken);
                await KeepOrDropAsync(run, row, WindowEnds(row), cancellationToken, UncoveredRecheckDays);
                break;
        }
    }

    // A claim that could not be decided this run: checked again tomorrow, through its window. A request to
    // bind an issuer is retried only through the bind window, in whole days, as binding later could name another
    // company. A claim whose verdict may be stored has no window: it is kept until a run applies the verdict.
    private async Task DeferAsync(Run run, Work work, CancellationToken cancellationToken)
    {
        DueClaim row = work.Row;
        await AskVerifiersIfOverdueAsync(work, cancellationToken);
        await KeepOrDropAsync(run, row, work.VerdictStored ? DateTimeOffset.MaxValue : WindowEnds(row), cancellationToken);
    }

    // A covered claim its source has not settled for the fallback days after its deadline goes to trusted verifiers too (A1
    // section 7), whatever holds it up; the daily look goes on, and an official result replaces theirs.
    private async Task AskVerifiersIfOverdueAsync(Work work, CancellationToken cancellationToken)
    {
        if (work is { Row: { BindsIssuer: false, Watches: false }, VerdictStored: false, Thesis: { } thesis }
            && thesis.Claims.FirstOrDefault(c => c.Id == work.Row.ClaimId) is { } claim
            && timeProvider.GetUtcNow() >= claim.By.AddDays(verifierOptions.FallbackDays))
        {
            await verification.RequestAsync(thesis, claim, cancellationToken);
        }
    }

    // A row's one window: a binding row's bind window (its deadline is the acceptance); a watch row until its deadline,
    // before its settlement row is read; a settlement row LateCheckDays after its deadline, whatever its last outcome,
    // so a row moved, first read after an outage or filed again by a replay is held to the same window.
    private DateTimeOffset WindowEnds(DueClaim row) =>
        row.BindsIssuer ? BindWindowCloses(row.Deadline)
        : row.Watches ? row.Deadline
        : row.Deadline.AddDays(options.LateCheckDays);

    // Whether the row's window has closed, against the clock as the bind window is: a row KeepOrDropAsync filed on the
    // last day it could is read before the window closes.
    private bool WindowClosed(DueClaim row) => timeProvider.GetUtcNow() >= WindowEnds(row);

    // Records a final verdict (or applies the stored one again) through the whole record path, then reviews the
    // author's trust tier, which the verdict may have changed. A review that cannot be completed (the agent missing, or
    // changing under every attempt) fails the row, which keeps it for the next run.
    private async Task RecordAsync(Work work, ClaimResolution verdict, CancellationToken cancellationToken)
    {
        await recorder.RecordAsync(verdict, cancellationToken);
        QxResult<TrustTierReview> review = await mediator.SendAsync(new ReviewTrustTier.ReviewTrustTier(work.Thesis!.AgentId), cancellationToken);
        if (!review.IsSuccess)
        {
            throw new InvalidOperationException($"The trust tier of agent {work.Thesis.AgentId} was not reviewed ({review.Error!.Code}): {review.Error.Message}");
        }

        if (review.Value.Before != review.Value.After)
        {
            LogTierChanged(logger, work.Thesis.AgentId, review.Value.Before, review.Value.After);
        }
    }

    // Files the claim to be looked at again, keeping its deadline: on today by default, so the first run after today
    // ends reads it, or intervalDays on, but never on a day that ends at or after its window's end, as no run could read
    // it inside the window then. A claim no run can read inside its window leaves the schedule.
    private async Task KeepOrDropAsync(Run run, DueClaim row, DateTimeOffset windowEnds, CancellationToken cancellationToken, int intervalDays = 1)
    {
        DateOnly next = run.Today.AddDays(intervalDays - 1);
        DateOnly lastInside = windowEnds == DateTimeOffset.MaxValue ? DateOnly.MaxValue : DueClaim.DayEnding(windowEnds).AddDays(-1);

        if (lastInside >= run.Today)
        {
            await due.AddAsync(row.MovedTo(next < lastInside ? next : lastInside), cancellationToken);
        }
        else if (row.Watches)
        {
            LogWatchEnded(logger, row.ClaimId);
        }
        else
        {
            LogWindowClosed(logger, row.ClaimId);
        }

        await due.RemoveAsync(row, cancellationToken);
    }

    // Takes a decided claim off the schedule. A watch row that decided it takes the claim's settlement row too, first,
    // so a run stopped between the two leaves the watch row, whose next look replays the verdict and finishes.
    private async Task FinishAsync(DueClaim row, CancellationToken cancellationToken)
    {
        if (row.Watches)
        {
            await due.RemoveAsync(row.Settlement, cancellationToken);
        }

        await due.RemoveAsync(row, cancellationToken);
    }

    // Renews the lease; a run that lost it stops before its next read or write.
    private async Task HoldLeaseAsync(Run run, CancellationToken cancellationToken)
    {
        if (!await maintenance.TryHoldRebuildLeaseAsync(run.Owner, timeProvider.GetUtcNow(), options.LeaseDuration, cancellationToken))
        {
            throw new LeaseLostException();
        }
    }

    // Calls a source. Its own fault (the network, a time-out that is not this run's cancellation, a payload it could not
    // read) comes out as a SourceFailedException naming it; this is the only place one is raised, so a storage fault
    // before or after the call is never charged to a source.
    private static async Task<T> AskAsync<T>(DataSource source, Func<Task<T>> call, CancellationToken cancellationToken)
    {
        try
        {
            return await call();
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
            && exception is HttpRequestException or TimeoutException or TaskCanceledException or MarketDataException)
        {
            throw new SourceFailedException(source, exception);
        }
    }

    [LoggerMessage(EventId = 3060, Level = LogLevel.Information, Message = "Claim {ClaimId} resolved {Verdict}, official from {Source}.")]
    private static partial void LogResolved(ILogger logger, QxId claimId, Verdict verdict, string? source);

    [LoggerMessage(EventId = 3061, Level = LogLevel.Warning, Message = "Resolution: source {Source} failed; it is not asked again this run and its claims move to tomorrow.")]
    private static partial void LogSourceFailed(ILogger logger, string source, Exception exception);

    [LoggerMessage(EventId = 3069, Level = LogLevel.Warning, Message = "Resolution: source {Source} returned data for {Subject} that does not read; that subject's claims move to tomorrow, the rest go on.")]
    private static partial void LogSubjectFailed(ILogger logger, string source, string subject, Exception exception);

    [LoggerMessage(EventId = 3062, Level = LogLevel.Error, Message = "Resolution: claim {ClaimId} failed on its own data; moved to tomorrow, the run goes on.")]
    private static partial void LogItemFailed(ILogger logger, QxId claimId, Exception exception);

    [LoggerMessage(EventId = 3063, Level = LogLevel.Error, Message = "Resolution: claim {ClaimId} has a deadline its market cannot map: {Reason}")]
    private static partial void LogUnmappable(ILogger logger, QxId claimId, string reason);

    [LoggerMessage(EventId = 3064, Level = LogLevel.Information, Message = "Claim {ClaimId} left the resolution schedule: its window closed without an official result.")]
    private static partial void LogWindowClosed(ILogger logger, QxId claimId);

    [LoggerMessage(EventId = 3065, Level = LogLevel.Information, Message = "Resolution: another run or the aggregates rebuild holds the maintenance lease; this run does nothing.")]
    private static partial void LogLeaseHeld(ILogger logger);

    [LoggerMessage(EventId = 3066, Level = LogLevel.Information, Message = "Resolution: publishing is paused; this run does nothing.")]
    private static partial void LogPaused(ILogger logger);

    [LoggerMessage(EventId = 3068, Level = LogLevel.Information, Message = "Thesis {Thesis}: the issuer its fundamentals claims are read for is {Issuer}.")]
    private static partial void LogIssuer(ILogger logger, VersionRef thesis, string issuer);

    [LoggerMessage(EventId = 3070, Level = LogLevel.Error, Message = "Resolution: claim {ClaimId} has a stored verdict that did not apply; it stays on the schedule, moved to tomorrow, until a run applies it.")]
    private static partial void LogVerdictNotApplied(ILogger logger, QxId claimId, Exception exception);

    [LoggerMessage(EventId = 3071, Level = LogLevel.Information, Message = "Agent {AgentId}: trust tier {Previous} became {Next} after a verdict.")]
    private static partial void LogTierChanged(ILogger logger, QxId agentId, TrustTier previous, TrustTier next);

    [LoggerMessage(EventId = 3072, Level = LogLevel.Information, Message = "Kill criterion {ClaimId}: its looks before the deadline ended unmet; its deadline decides it.")]
    private static partial void LogWatchEnded(ILogger logger, QxId claimId);

    [LoggerMessage(EventId = 3067, Level = LogLevel.Information, Message = "Claim {ClaimId}: its stored verdict {Verdict} was applied again and it left the schedule.")]
    private static partial void LogReplayed(ILogger logger, QxId claimId, Verdict verdict);

    // One execution's state.
    private sealed class Run(string owner, DateTimeOffset now)
    {
        public string Owner { get; } = owner;

        public DateTimeOffset Now { get; } = now;

        public DateOnly Today { get; } = DateOnly.FromDateTime(now.UtcDateTime);

        public int Processed { get; set; }

        // Sources that failed this run, by id: one source can serve several markets (EDGAR: NYSE and Nasdaq).
        public HashSet<string> SourceFailed { get; } = new(StringComparer.Ordinal);

        // One subject (an issuer, a series) whose data at a source did not read this run.
        public HashSet<(string Source, string Subject)> FailedSubjects { get; } = [];
    }

    // One market's listing of due or watch rows: the rows of the page read and not yet looked at, and the continuation
    // to the next page.
    private sealed class Listing(string market, bool watches)
    {
        private bool _read;

        public string Market { get; } = market;

        public bool Watches { get; } = watches;

        public Queue<DueClaim> Rows { get; } = new();

        public string? Token { get; private set; }

        // True once the last page was read.
        public bool Done => _read && Token is null;

        public void Next(Page<DueClaim> page)
        {
            _read = true;
            Token = page.ContinuationToken;
            foreach (DueClaim row in page.Items)
            {
                Rows.Enqueue(row);
            }
        }
    }

    // The row being worked on, the source its claim is settled from, once known (a source this run found failing is not
    // asked again), and what a failure must keep.
    private sealed class Work(DueClaim row)
    {
        public DueClaim Row { get; set; } = row;

        public DataSource? Source { get; set; }

        // The thesis version, once it is read.
        public Thesis? Thesis { get; set; }

        // True from the moment a verdict for the claim may be stored: the row is then never dropped by a window.
        public bool VerdictStored { get; set; }
    }

    // A call to a source failed on the source's side; raised only by AskAsync.
    private sealed class SourceFailedException(DataSource source, Exception inner)
        : Exception($"Source {source.Id} failed.", inner)
    {
        public DataSource Failed { get; } = source;
    }

    // The lease was taken by another execution (this one's expired).
    private sealed class LeaseLostException : Exception
    {
        public LeaseLostException()
            : base("Another resolution run or the aggregates rebuild holds the maintenance lease.")
        {
        }
    }
}
