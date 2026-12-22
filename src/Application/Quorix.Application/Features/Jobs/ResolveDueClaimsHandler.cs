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
/// <item>stamps the thesis version's entry reference first when a price claim needs it and the source has the close;</item>
/// <item><see cref="ResolutionOutcome.Resolved"/>: records the official verdict (<see cref="ResolutionRecorder"/>) and
/// removes the claim from the schedule;</item>
/// <item><see cref="ResolutionOutcome.NotYetAvailable"/>: moves it to tomorrow, until
/// <see cref="ResolutionOptions.LateCheckDays"/> after its deadline;</item>
/// <item><see cref="ResolutionOutcome.Unavailable"/> (no enabled source covers it): moves it to tomorrow, until
/// <see cref="ResolutionOptions.WindowDays"/> after its deadline, so it stays visible to the verification that will
/// handle it and is picked up if a source covering it is turned on. Past the window it leaves the schedule and stays
/// unverified, which reads show.</item>
/// </list>
/// </summary>
/// <remarks>
/// <para>
/// Every step is idempotent, so overlapping or repeated runs are safe: a verdict is insert-if-absent (the first one
/// stored wins and is the one applied), an entry is insert-if-absent, and a move adds tomorrow's row before removing
/// today's, so a run that stops between the two leaves a duplicate the next run removes, never a lost claim. A claim
/// is looked at once per run: tomorrow is outside the days read.
/// </para>
/// <para>
/// Sources are independent services: one that fails (network, time-out, a malformed payload) stops only the rest of
/// that market's work this run; its claims stay where they are for the next run, and the other markets go on. A storage
/// fault stops the run. A claim whose schedule row names a thesis or claim that is not stored, or whose deadline its
/// market cannot map, is logged and left in place (<see cref="JobFailures"/>).
/// </para>
/// </remarks>
public sealed partial class ResolveDueClaimsHandler(
    IDueClaimStore due,
    IThesisStore theses,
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
        DateTimeOffset now = timeProvider.GetUtcNow();
        DateOnly today = DateOnly.FromDateTime(now.UtcDateTime);
        int processed = 0;
        foreach (string market in markets.Codes)
        {
            for (DateOnly day = today.AddDays(-options.LookbackDays); day <= today; day = day.AddDays(1))
            {
                (int done, bool more, bool sourceFailed) = await ResolveDayAsync(market, day, now, today, MaxPerRun - processed, cancellationToken);
                processed += done;
                if (more)
                {
                    return QxResult.Success(new JobRun(processed, Finished: false));
                }

                if (sourceFailed)
                {
                    break;
                }
            }
        }

        return QxResult.Success(new JobRun(processed, Finished: true));
    }

    // One market's day, page by page. Returns how many claims it looked at, whether it stopped at the bound with more
    // left, and whether a source failed (the rest of the market waits for the next run).
    private async Task<(int Done, bool More, bool SourceFailed)> ResolveDayAsync(string market, DateOnly day, DateTimeOffset now, DateOnly today, int budget, CancellationToken cancellationToken)
    {
        int done = 0;
        string? token = null;
        do
        {
            Page<DueClaim> page = await due.ListAsync(market, day, PageSize, token, cancellationToken);
            List<(DueClaim Row, ClaimToResolve Item)> batch = [];
            foreach (DueClaim row in page.Items)
            {
                if (done == budget)
                {
                    await SettleAsync(batch, now, today, cancellationToken);
                    return (done, true, false);
                }

                done++;
                try
                {
                    if (await LoadAsync(row, now, cancellationToken) is { } item)
                    {
                        batch.Add((row, item));
                    }
                }
                catch (Exception exception) when (IsSourceFailure(exception, cancellationToken))
                {
                    LogSourceFailed(logger, market, exception);
                    return (done, false, true);
                }
                catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
                {
                    LogItemFailed(logger, row.ClaimId, exception);
                }
            }

            try
            {
                await SettleAsync(batch, now, today, cancellationToken);
            }
            catch (Exception exception) when (IsSourceFailure(exception, cancellationToken))
            {
                LogSourceFailed(logger, market, exception);
                return (done, false, true);
            }

            token = page.ContinuationToken;
        }
        while (token is not null);

        return (done, false, false);
    }

    // The claim with its thesis version and entry, stamping the entry first when the claim needs one; null when the
    // claim is not due yet (its deadline is later today) or its row names nothing stored.
    private async Task<ClaimToResolve?> LoadAsync(DueClaim row, DateTimeOffset now, CancellationToken cancellationToken)
    {
        Thesis thesis = await theses.GetAsync(row.Thesis.Id, row.Thesis.Version, cancellationToken)
            ?? throw new InvalidOperationException($"The due claim's thesis version {row.Thesis} is not stored.");
        Claim claim = thesis.Claims.FirstOrDefault(c => c.Id == row.ClaimId)
            ?? throw new InvalidOperationException($"Claim {row.ClaimId} is not part of {row.Thesis}.");
        if (claim.By > now)
        {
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

        return new ClaimToResolve(claim, thesis.Ref, thesis.Instrument, entry);
    }

    private async Task SettleAsync(List<(DueClaim Row, ClaimToResolve Item)> batch, DateTimeOffset now, DateOnly today, CancellationToken cancellationToken)
    {
        if (batch.Count == 0)
        {
            return;
        }

        ResolutionBatch result = await resolution.ResolveAsync([.. batch.Select(b => b.Item)], now, cancellationToken);
        foreach (ResolutionFailure failure in result.Failures)
        {
            LogUnmappable(logger, failure.ClaimId, failure.Message);
        }

        foreach (ClaimOutcome outcome in result.Outcomes)
        {
            (DueClaim row, ClaimToResolve item) = batch.First(b => b.Row.ClaimId == outcome.ClaimId && b.Row.Thesis == outcome.Thesis);
            switch (outcome.Outcome)
            {
                case ResolutionOutcome.Resolved:
                    await recorder.RecordAsync(outcome.Resolution!, cancellationToken);
                    await due.RemoveAsync(row.Market, row.Date, row.ClaimId, cancellationToken);
                    LogResolved(logger, row.ClaimId, outcome.Resolution!.Verdict, outcome.Resolution.Verification.Attribution);
                    break;
                case ResolutionOutcome.NotYetAvailable:
                    await KeepOrDropAsync(row, item.Claim.By.AddDays(options.LateCheckDays), now, today, cancellationToken);
                    break;
                default:
                    await KeepOrDropAsync(row, item.Claim.By.AddDays(options.WindowDays), now, today, cancellationToken);
                    break;
            }
        }
    }

    // Moves the claim to tomorrow while its window is open, otherwise takes it off the schedule.
    private async Task KeepOrDropAsync(DueClaim row, DateTimeOffset windowEnds, DateTimeOffset now, DateOnly today, CancellationToken cancellationToken)
    {
        if (now < windowEnds)
        {
            await due.AddAsync(row with { Date = today.AddDays(1) }, cancellationToken);
        }
        else
        {
            LogWindowClosed(logger, row.ClaimId);
        }

        await due.RemoveAsync(row.Market, row.Date, row.ClaimId, cancellationToken);
    }

    // A source's own fault: the network, a time-out that is not this run's cancellation, or a payload it could not read.
    private static bool IsSourceFailure(Exception exception, CancellationToken cancellationToken) =>
        !cancellationToken.IsCancellationRequested
        && exception is HttpRequestException or TimeoutException or TaskCanceledException or MarketDataException;

    [LoggerMessage(EventId = 3060, Level = LogLevel.Information, Message = "Claim {ClaimId} resolved {Verdict}, official from {Source}.")]
    private static partial void LogResolved(ILogger logger, QxId claimId, Verdict verdict, string? source);

    [LoggerMessage(EventId = 3061, Level = LogLevel.Warning, Message = "Resolution: a source for market {Market} failed; its claims wait for the next run.")]
    private static partial void LogSourceFailed(ILogger logger, string market, Exception exception);

    [LoggerMessage(EventId = 3062, Level = LogLevel.Error, Message = "Resolution: claim {ClaimId} failed on its own data; left in place, the run goes on.")]
    private static partial void LogItemFailed(ILogger logger, QxId claimId, Exception exception);

    [LoggerMessage(EventId = 3063, Level = LogLevel.Error, Message = "Resolution: claim {ClaimId} has a deadline its market cannot map: {Reason}")]
    private static partial void LogUnmappable(ILogger logger, QxId claimId, string reason);

    [LoggerMessage(EventId = 3064, Level = LogLevel.Information, Message = "Claim {ClaimId} left the resolution schedule: its window closed without an official result.")]
    private static partial void LogWindowClosed(ILogger logger, QxId claimId);
}
