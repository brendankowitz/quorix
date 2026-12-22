// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Configuration;
using Quorix.Application.Resolutions;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Markets;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Reads each market's <c>Due</c> schedule from <see cref="ResolutionOptions.LookbackDays"/> days ago through today,
/// and for every claim whose deadline has passed:
/// <list type="bullet">
/// <item>a verdict already stored for it (a run that stopped after storing it) is applied again and the claim leaves the
/// schedule, before any source is asked;</item>
/// <item>otherwise the thesis version's entry reference is stamped first when a price claim needs it and the source
/// has the close;</item>
/// <item><see cref="ResolutionOutcome.Resolved"/>: records the official verdict (<see cref="ResolutionRecorder"/>) and
/// removes the claim from the schedule;</item>
/// <item><see cref="ResolutionOutcome.NotYetAvailable"/>: moves it to tomorrow, until
/// <see cref="ResolutionOptions.LateCheckDays"/> after its deadline;</item>
/// <item><see cref="ResolutionOutcome.Unavailable"/> (no enabled source covers it): moves it to tomorrow, until
/// <see cref="ResolutionOptions.WindowDays"/> after its deadline, so it stays visible to the verification that will
/// handle it and is picked up if a source covering it is turned on. Past the window it leaves the schedule and stays
/// unverified, which reads show;</item>
/// <item>anything that stops a claim from being decided this run (its source failed, its row names data that does not
/// read, its deadline cannot be mapped) also moves it to tomorrow, until <see cref="ResolutionOptions.LateCheckDays"/>
/// after its deadline.</item>
/// </list>
/// </summary>
/// <remarks>
/// <para>
/// <b>Progress.</b> Every due claim a run looks at leaves the days the job reads: settled, moved to tomorrow (keeping its
/// deadline, <see cref="DueClaim.By"/>, so its window does not move) or dropped when its window closed. So the next run
/// starts on claims not yet looked at, a claim that keeps failing costs one look a day and cannot starve the rest, and
/// no claim is left behind in a day that drops out of the look-back while its window is open. A claim not due yet (its
/// deadline later today) is passed over by its row's deadline, without reads and outside the run's bound.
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
/// is insert-if-absent, and a move adds tomorrow's row before removing today's, so a run that stops between the two
/// leaves a duplicate the next run removes, never a lost claim.
/// </para>
/// <para>
/// Sources are independent services: one that fails (network, time-out, a malformed payload) is not asked again this
/// run, and its market's claims move to tomorrow; the other markets go on. A claim whose own data fails
/// (<see cref="JobFailures.IsItemFailure"/>) is logged and moved, and the run goes on. A storage fault stops the run.
/// </para>
/// </remarks>
public sealed partial class ResolveDueClaimsHandler(
    IDueClaimStore due,
    IThesisStore theses,
    IMaintenanceStore maintenance,
    MarketRegistry markets,
    ClaimResolutionService resolution,
    ResolutionRecorder recorder,
    ResolutionOptions options,
    TimeProvider timeProvider,
    ILogger<ResolveDueClaimsHandler> logger) : IRequestHandler<ResolveDueClaims, QxResult<JobRun>>
{
    /// <summary>The most due claims one run looks at; the next run continues.</summary>
    public const int MaxPerRun = 500;

    private const int PageSize = 100;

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
        DateOnly today = run.Today;
        foreach (string market in markets.Codes)
        {
            for (DateOnly day = today.AddDays(-options.LookbackDays); day <= today; day = day.AddDays(1))
            {
                if (!await ResolveDayAsync(run, market, day, cancellationToken))
                {
                    return new JobRun(run.Processed, Finished: false);
                }
            }
        }

        return new JobRun(run.Processed, Finished: true);
    }

    // One market's day, page by page. False when the run reached its bound with due claims left.
    private async Task<bool> ResolveDayAsync(Run run, string market, DateOnly day, CancellationToken cancellationToken)
    {
        string? token = null;
        do
        {
            await HoldLeaseAsync(run, cancellationToken);
            Page<DueClaim> page = await due.ListAsync(market, day, PageSize, token, cancellationToken);
            List<(DueClaim Row, ClaimToResolve Item)> batch = [];
            foreach (DueClaim row in page.Items)
            {
                if (row.By > run.Now)
                {
                    continue;
                }

                if (run.Processed == MaxPerRun)
                {
                    await SettleAsync(run, market, batch, cancellationToken);
                    return false;
                }

                run.Processed++;
                try
                {
                    if (await PrepareAsync(run, row, cancellationToken) is { } item)
                    {
                        batch.Add((row, item));
                    }
                }
                catch (Exception exception) when (IsSourceFailure(exception, cancellationToken))
                {
                    await SourceFailedAsync(run, market, [.. batch.Select(b => b.Row), row], exception, cancellationToken);
                    batch.Clear();
                }
                catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
                {
                    LogItemFailed(logger, row.ClaimId, exception);
                    await DeferAsync(run, row, cancellationToken);
                }
            }

            await SettleAsync(run, market, batch, cancellationToken);
            token = page.ContinuationToken;
        }
        while (token is not null);

        return true;
    }

    // The claim with its thesis version and entry, stamping the entry first when the claim needs one. Null when the
    // claim is not asked about this run: a verdict stored for it was replayed and it left the schedule, it is not due
    // yet (a row without its deadline, which is written back with it so later runs pass it over unread), or its
    // market's source failed earlier this run and it moved to tomorrow. A stored verdict is replayed first, whatever
    // the source's state: it needs no source, and the replay repairs every projection a crash part way left behind.
    private async Task<ClaimToResolve?> PrepareAsync(Run run, DueClaim row, CancellationToken cancellationToken)
    {
        Thesis thesis = await theses.GetAsync(row.Thesis.Id, row.Thesis.Version, cancellationToken)
            ?? throw new InvalidOperationException($"The due claim's thesis version {row.Thesis} is not stored.");
        Claim claim = thesis.Claims.FirstOrDefault(c => c.Id == row.ClaimId)
            ?? throw new InvalidOperationException($"Claim {row.ClaimId} is not part of {row.Thesis}.");
        if (row.BindsIssuer)
        {
            await BindIssuerAsync(run, row, thesis, cancellationToken);
            return null;
        }

        if (row.By is null)
        {
            await due.AddAsync(row with { By = claim.By }, cancellationToken);
        }

        if (claim.By > run.Now)
        {
            return null;
        }

        if ((await theses.GetResolutionsAsync(thesis.Ref, cancellationToken)).FirstOrDefault(r => r.ClaimId == claim.Id) is { } stored)
        {
            // The whole record path, not only the counts: it repeats the kill-criterion projection too, and every
            // step is idempotent, so a verdict stored by a run that failed part way is finished here.
            await recorder.RecordAsync(stored, cancellationToken);
            await due.RemoveAsync(row.Market, row.Date, row.ClaimId, cancellationToken);
            LogReplayed(logger, row.ClaimId, stored.Verdict);
            return null;
        }

        if (run.SourceFailed.Contains(row.Market))
        {
            await DeferAsync(run, row with { By = claim.By }, cancellationToken);
            return null;
        }

        PriceObservation? entry = await theses.GetEntryAsync(thesis.Ref, cancellationToken);
        if (entry is null
            && markets.TryGet(thesis.Instrument.Market, out IMarketResolver? resolver)
            && resolver.OfficialSourceFor(thesis.Instrument, claim.Metric) is not null
            && resolver.NeedsOf(claim).HasFlag(ResolutionNeeds.Prices)
            && await resolver.StampEntryAsync(thesis.Instrument, thesis.PublishedAt, cancellationToken) is { } stamped)
        {
            // Insert-if-absent: of two runs stamping at once, the entry stored first is the one every claim uses.
            await theses.TryStampEntryAsync(thesis.Ref, stamped, cancellationToken);
            entry = await theses.GetEntryAsync(thesis.Ref, cancellationToken);
        }

        string? issuer = markets.TryGet(thesis.Instrument.Market, out IMarketResolver? market) && market.NeedsOf(claim).HasFlag(ResolutionNeeds.Fundamentals)
            ? await IssuerAsync(run, thesis, market, cancellationToken)
            : null;
        return new ClaimToResolve(claim, thesis.Ref, thesis.Instrument, entry, issuer, thesis.PublishedAt);
    }

    // A row asking for the version's issuer near acceptance: bound now (or found bound) and taken off the schedule. A
    // failing source moves it to tomorrow while the bind window is open.
    private async Task BindIssuerAsync(Run run, DueClaim row, Thesis thesis, CancellationToken cancellationToken)
    {
        if (run.SourceFailed.Contains(row.Market))
        {
            await DeferAsync(run, row, cancellationToken);
            return;
        }

        string? issuer = markets.TryGet(thesis.Instrument.Market, out IMarketResolver? market)
            ? await IssuerAsync(run, thesis, market, cancellationToken)
            : null;
        await due.RemoveAsync(row.Market, row.Date, row.ClaimId, cancellationToken);
        LogIssuer(logger, thesis.Ref, issuer ?? "none");
    }

    // The issuer bound to the version, binding it first while the bind window from acceptance is open. Null when none
    // is bound and none can be now: the market has no enabled fundamentals source, the source knows no single issuer
    // for the instrument, or the window has closed. Insert-if-absent, so of two runs binding at once the first wins.
    private async Task<string?> IssuerAsync(Run run, Thesis thesis, IMarketResolver market, CancellationToken cancellationToken)
    {
        if (await theses.GetIssuerAsync(thesis.Ref, cancellationToken) is { } bound)
        {
            return bound;
        }

        if (run.Now >= thesis.PublishedAt.AddDays(options.IssuerBindDays)
            || market.Fundamentals is not { Enabled: true } source
            || await source.IdentifyAsync(thesis.Instrument, cancellationToken) is not { } identified)
        {
            return null;
        }

        await theses.TryBindIssuerAsync(thesis.Ref, identified, cancellationToken);
        return await theses.GetIssuerAsync(thesis.Ref, cancellationToken);
    }

    // Asks the sources about a batch, then acts on each claim's outcome on its own: one whose recording fails on its
    // own data is logged and moved, and the rest go on.
    private async Task SettleAsync(Run run, string market, List<(DueClaim Row, ClaimToResolve Item)> batch, CancellationToken cancellationToken)
    {
        if (batch.Count == 0)
        {
            return;
        }

        await HoldLeaseAsync(run, cancellationToken);
        ResolutionBatch result;
        try
        {
            result = await resolution.ResolveAsync([.. batch.Select(b => b.Item)], run.Now, cancellationToken);
        }
        catch (Exception exception) when (IsSourceFailure(exception, cancellationToken))
        {
            await SourceFailedAsync(run, market, [.. batch.Select(b => b.Row)], exception, cancellationToken);
            return;
        }

        foreach (ResolutionFailure failure in result.Failures)
        {
            LogUnmappable(logger, failure.ClaimId, failure.Message);
            await DeferAsync(run, batch.First(b => b.Row.ClaimId == failure.ClaimId).Row, cancellationToken);
        }

        foreach (ClaimOutcome outcome in result.Outcomes)
        {
            (DueClaim row, ClaimToResolve item) = batch.First(b => b.Row.ClaimId == outcome.ClaimId && b.Row.Thesis == outcome.Thesis);
            try
            {
                await SettleOneAsync(run, row with { By = item.Claim.By }, item, outcome, cancellationToken);
            }
            catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
            {
                LogItemFailed(logger, row.ClaimId, exception);
                await DeferAsync(run, row with { By = item.Claim.By }, cancellationToken);
            }
        }
    }

    private async Task SettleOneAsync(Run run, DueClaim row, ClaimToResolve item, ClaimOutcome outcome, CancellationToken cancellationToken)
    {
        switch (outcome.Outcome)
        {
            case ResolutionOutcome.Resolved:
                await recorder.RecordAsync(outcome.Resolution!, cancellationToken);
                await due.RemoveAsync(row.Market, row.Date, row.ClaimId, cancellationToken);
                LogResolved(logger, row.ClaimId, outcome.Resolution!.Verdict, outcome.Resolution.Verification.Attribution);
                break;
            case ResolutionOutcome.NotYetAvailable:
                await theses.RecordClaimCheckAsync(item.Thesis, new ClaimCheck(row.ClaimId, ClaimCheckResult.AwaitingData, run.Now), cancellationToken);
                await KeepOrDropAsync(run, row, row.Deadline.AddDays(options.LateCheckDays), cancellationToken);
                break;
            default:
                await theses.RecordClaimCheckAsync(item.Thesis, new ClaimCheck(row.ClaimId, ClaimCheckResult.NotCovered, run.Now), cancellationToken);
                await KeepOrDropAsync(run, row, row.Deadline.AddDays(options.WindowDays), cancellationToken);
                break;
        }
    }

    // A source failed: it is not asked again this run, and the claims it was asked about, and the rest of its market's
    // due claims this run reaches, move to tomorrow.
    private async Task SourceFailedAsync(Run run, string market, IReadOnlyList<DueClaim> rows, Exception exception, CancellationToken cancellationToken)
    {
        LogSourceFailed(logger, market, exception);
        run.SourceFailed.Add(market);
        foreach (DueClaim row in rows)
        {
            await DeferAsync(run, row, cancellationToken);
        }
    }

    // A claim that could not be decided this run: checked again tomorrow, through its longest window. A request to
    // bind an issuer is retried only through the bind window, as binding later could name another company.
    private Task DeferAsync(Run run, DueClaim row, CancellationToken cancellationToken) =>
        KeepOrDropAsync(run, row, row.Deadline.AddDays(row.BindsIssuer ? options.IssuerBindDays : options.LateCheckDays), cancellationToken);

    // Moves the claim to tomorrow, keeping its deadline, while its window is open; otherwise takes it off the schedule.
    private async Task KeepOrDropAsync(Run run, DueClaim row, DateTimeOffset windowEnds, CancellationToken cancellationToken)
    {
        if (run.Now < windowEnds)
        {
            await due.AddAsync(row.MovedTo(run.Today.AddDays(1)), cancellationToken);
        }
        else
        {
            LogWindowClosed(logger, row.ClaimId);
        }

        await due.RemoveAsync(row.Market, row.Date, row.ClaimId, cancellationToken);
    }

    // Renews the lease; a run that lost it stops before its next read or write.
    private async Task HoldLeaseAsync(Run run, CancellationToken cancellationToken)
    {
        if (!await maintenance.TryHoldRebuildLeaseAsync(run.Owner, timeProvider.GetUtcNow(), options.LeaseDuration, cancellationToken))
        {
            throw new LeaseLostException();
        }
    }

    // A source's own fault: the network, a time-out that is not this run's cancellation, or a payload it could not read.
    private static bool IsSourceFailure(Exception exception, CancellationToken cancellationToken) =>
        !cancellationToken.IsCancellationRequested
        && exception is HttpRequestException or TimeoutException or TaskCanceledException or MarketDataException;

    [LoggerMessage(EventId = 3060, Level = LogLevel.Information, Message = "Claim {ClaimId} resolved {Verdict}, official from {Source}.")]
    private static partial void LogResolved(ILogger logger, QxId claimId, Verdict verdict, string? source);

    [LoggerMessage(EventId = 3061, Level = LogLevel.Warning, Message = "Resolution: a source for market {Market} failed; its claims move to tomorrow.")]
    private static partial void LogSourceFailed(ILogger logger, string market, Exception exception);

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

    [LoggerMessage(EventId = 3067, Level = LogLevel.Information, Message = "Claim {ClaimId}: its stored verdict {Verdict} was applied again and it left the schedule.")]
    private static partial void LogReplayed(ILogger logger, QxId claimId, Verdict verdict);

    // One execution's state.
    private sealed class Run(string owner, DateTimeOffset now)
    {
        public string Owner { get; } = owner;

        public DateTimeOffset Now { get; } = now;

        public DateOnly Today { get; } = DateOnly.FromDateTime(now.UtcDateTime);

        public int Processed { get; set; }

        public HashSet<string> SourceFailed { get; } = new(StringComparer.Ordinal);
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
