// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Concurrent;
using Autofac;
using Quorix.Application.Configuration;
using Quorix.Application.Content;
using Quorix.Application.Features.AgentReads;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Features.Views;
using Quorix.Application.Markets;
using Quorix.Application.Results;
using Quorix.Application.Reads;
using Quorix.Application.Views;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;
using Quorix.Markets;

namespace Quorix.Application.Tests.Features;

/// <summary>
/// The resolution job (Amendment A1, section 7): due claims settle officially from a source that covers them, wait
/// for data that is not in yet, stay unverified and visible when no source covers them, and survive a failing source.
/// </summary>
public sealed class ResolveDueClaimsTests
{
    private static readonly InstrumentRef Btc = InstrumentRef.Create("CRYPTO", "BTC-USD");

    // The thesis is published on 2 March 2026; its claim "price > 70 at 12 March" has its deadline at 13 March 00:00 UTC.
    private static readonly DateTimeOffset Deadline = new(2026, 3, 13, 0, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAPriceClaimPastItsDeadline_WhenTheJobRuns_ThenTheEntryIsStampedTheVerdictIsOfficialCountedAndTheRowRemoved()
    {
        // Arrange
        using TestHost host = new();
        Thesis thesis = await PublishAsync(host);
        host.Prices.Set(Btc, DailyCloses(80m), Deadline.AddDays(5));
        host.Time.SetUtcNow(Deadline.AddHours(1));

        // Act
        JobRun run = await RunAsync(host);

        // Assert
        run.Finished.ShouldBeTrue();
        (await host.Theses.GetEntryAsync(thesis.Ref, Ct)).ShouldNotBeNull().Observation.At.ShouldBe(new DateTimeOffset(2026, 3, 3, 0, 0, 0, TimeSpan.Zero));
        ClaimResolution verdict = (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldHaveSingleItem();
        verdict.Verdict.ShouldBe(Verdict.Supported);
        verdict.Verification.Level.ShouldBe(VerificationLevel.Official);
        verdict.Verification.Attribution.ShouldBe("test");
        verdict.Verification.SourceRef.ShouldBe("CRYPTO:BTC-USD close 2026-03-03 to 2026-03-13");
        host.DueClaims.All.ShouldBeEmpty();
        (await host.TrackRecords.GetAgentAsync(thesis.AgentId, Ct)).Supported.ShouldBe(1);
        ThesisClaim claim = (await host.SendAsync(new GetThesisView(new NodeRef(NodeType.Thesis, thesis.Id).ToString()))).Value.Claims.ShouldHaveSingleItem();
        claim.Verification.Level.ShouldBe("official");
        claim.Verification.Label.ShouldBe("Official · test");
        claim.Verification.ObservedValue.ShouldBe("80");
        claim.Verification.Awaiting.ShouldBeFalse();
    }

    [Fact]
    public async Task GivenTheJobRunsAgain_WhenTheClaimIsAlreadySettled_ThenNothingChanges()
    {
        // Arrange
        using TestHost host = new();
        Thesis thesis = await PublishAsync(host);
        host.Prices.Set(Btc, DailyCloses(80m), Deadline.AddDays(5));
        host.Time.SetUtcNow(Deadline.AddHours(1));
        await RunAsync(host);
        host.DueClaims.All.ShouldBeEmpty();

        // Act: a duplicate row, as left by a run that stopped between adding and removing.
        await host.DueClaims.AddAsync(new DueClaim("CRYPTO", new DateOnly(2026, 3, 12), thesis.Claims[0].Id, thesis.Ref, Deadline), Ct);
        await RunAsync(host);

        // Assert
        (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldHaveSingleItem();
        (await host.TrackRecords.GetAgentAsync(thesis.AgentId, Ct)).Supported.ShouldBe(1, "a verdict is counted once");
        host.DueClaims.All.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenDataNotYetInForTheDeadline_WhenTheJobRuns_ThenTheClaimIsLookedAtDailyWhileTheLateCheckWindowIsOpen()
    {
        // Arrange: the window closes at 15 March 00:00, two days after the deadline.
        using TestHost host = new(b => b.RegisterInstance(new ResolutionOptions { LateCheckDays = 3 }));
        Thesis thesis = await PublishAsync(host);
        host.Prices.Set(Btc, DailyCloses(80m), Deadline.AddDays(-3));
        host.Time.SetUtcNow(Deadline.AddHours(1));

        // Act
        await RunAsync(host);
        DueClaim moved = host.DueClaims.All.ShouldHaveSingleItem();
        host.Time.SetUtcNow(Deadline.AddDays(1).AddHours(1));
        await RunAsync(host);
        DueClaim movedAgain = host.DueClaims.All.ShouldHaveSingleItem();
        host.Time.SetUtcNow(Deadline.AddDays(2).AddHours(1));
        await RunAsync(host);

        // Assert: filed on the day of each look, so the first run after that day ends reads it; the look on 15 March is
        // the last, as a row filed then could only be read on 16 March, once the window has closed.
        moved.Date.ShouldBe(new DateOnly(2026, 3, 13));
        movedAgain.Date.ShouldBe(new DateOnly(2026, 3, 14));
        host.DueClaims.All.ShouldBeEmpty("no run could read the claim again inside the late-check window");
        (await host.Theses.GetClaimChecksAsync(thesis.Ref, Ct)).ShouldAllBe(c => c.Result == ClaimCheckResult.AwaitingData);
        (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenNoEnabledSourceCoversTheClaim_WhenTheJobRunsDaily_ThenItIsLookedAtEveryTwoWeeksAwaitingVerificationAndLastInsideItsWindow()
    {
        // Arrange: a 90-day late-check window, which closes at 11 June 00:00 (90 does not fall on a 14-day step, so the
        // last look is capped to land inside it).
        InMemoryPriceSource disabled = new("test", PriceLicence.Full, enabled: false);
        disabled.Set(Btc, DailyCloses(80m), Deadline.AddDays(5));
        using TestHost host = new(b =>
        {
            b.Register(_ => new MarketRegistry([new CryptoSpotResolver(disabled)])).SingleInstance();
            b.RegisterInstance(new ResolutionOptions { LateCheckDays = 90 });
        });
        Thesis thesis = await PublishAsync(host);
        DateTimeOffset windowEnds = Deadline.AddDays(90);
        List<DateOnly> filed = [];
        ThesisClaim? shown = null;

        // Act: a run every day at 01:00 until the claim leaves the schedule, noting each day it is filed on.
        for (int day = 0; day < 100 && (day == 0 || host.DueClaims.All.Count > 0); day++)
        {
            host.Time.SetUtcNow(Deadline.AddDays(day).AddHours(1));
            await RunAsync(host);
            if (host.DueClaims.All.FirstOrDefault() is { } row && (filed.Count == 0 || filed[^1] != row.Date))
            {
                filed.Add(row.Date);
            }

            shown ??= (await host.SendAsync(new GetThesisView(new NodeRef(NodeType.Thesis, thesis.Id).ToString()))).Value.Claims.ShouldHaveSingleItem();
        }

        DateTimeOffset left = host.Time.GetUtcNow();

        // Assert: every 14 days, the last filing capped to 9 June, the last day that ends with the window open; that
        // look, on 10 June, takes it off, as no run could read it again before the window closes.
        filed.ShouldBe([
            new DateOnly(2026, 3, 26), new DateOnly(2026, 4, 9), new DateOnly(2026, 4, 23), new DateOnly(2026, 5, 7),
            new DateOnly(2026, 5, 21), new DateOnly(2026, 6, 4), new DateOnly(2026, 6, 9)]);
        left.ShouldBe(new DateTimeOffset(2026, 6, 10, 1, 0, 0, TimeSpan.Zero));
        left.ShouldBeLessThan(windowEnds);
        host.DueClaims.All.ShouldBeEmpty("the late-check window has closed");
        shown!.Verification.ShouldBe(new ClaimVerificationView("unverified", "none", "verified", "Unverified", Awaiting: true, null, null, null, null, new PeerCounts(0, 0, false)));
        (await host.Theses.GetClaimChecksAsync(thesis.Ref, Ct)).ShouldBeEmpty("with no source enabled, reads tell from the configuration");
        (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldBeEmpty("nothing is faked when no source covers the claim");
        (await host.Theses.GetEntryAsync(thesis.Ref, Ct)).ShouldBeNull("no entry is stamped from a disabled source");
    }

    [Fact]
    public async Task GivenNoEnabledSourceCoversTheClaim_WhenTheJobRunsDailyUnderTheDefaultWindow_ThenItIsLookedAtEveryTwoWeeksFor365Days()
    {
        // Arrange: A1's 365 days after the deadline, which closes at 13 March 2027 00:00.
        InMemoryPriceSource disabled = new("test", PriceLicence.Full, enabled: false);
        using TestHost host = new(b => b.Register(_ => new MarketRegistry([new CryptoSpotResolver(disabled)])).SingleInstance());
        await PublishAsync(host);
        int looks = 0;

        // Act: a run every day at 01:00 until the claim leaves the schedule, counting the runs that read it.
        for (int day = 0; day <= 400 && (day == 0 || host.DueClaims.All.Count > 0); day++)
        {
            DueClaim? before = host.DueClaims.All.SingleOrDefault();
            host.Time.SetUtcNow(Deadline.AddDays(day).AddHours(1));
            await RunAsync(host);
            looks += before is null || host.DueClaims.All.SingleOrDefault() != before ? 1 : 0;
        }

        // Assert: the deadline's look, then every 14 days; the last on 12 March 2027, inside the window.
        looks.ShouldBe(27);
        host.Time.GetUtcNow().ShouldBe(new DateTimeOffset(2027, 3, 12, 1, 0, 0, TimeSpan.Zero));
        host.Time.GetUtcNow().ShouldBeLessThan(Deadline.AddDays(ResolutionOptions.Default.LateCheckDays));
        host.DueClaims.All.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("on time", 100, true)]
    [InlineData("after an outage", 100, true)]
    [InlineData("after a replay", 100, true)]
    [InlineData("on time", 366, false)]
    [InlineData("after an outage", 366, false)]
    [InlineData("after a replay", 366, false)]
    public async Task GivenAnUncoveredClaimWhoseSourceIsTurnedOnLater_WhenItIsReadOnTimeAfterAnOutageOrAfterAReplay_ThenItSettlesTheSameWayOnlyInsideTheWindow(string route, int turnedOnDay, bool settles)
    {
        // Arrange: no source covers the claim at its deadline; one is turned on the given number of days after it. On
        // time, the job runs daily throughout; after an outage, not at all between the deadline and that day; after a
        // replay, daily, and then the accepted write's projection files the claim's original row again.
        SwitchableSource source = new(new InMemoryPriceSource("test", PriceLicence.Full)) { Enabled = false };
        source.Inner.Set(Btc, DailyCloses(80m), Deadline.AddDays(5));
        using TestHost host = new(b => b.Register(_ => new MarketRegistry([new CryptoSpotResolver(source)])).SingleInstance());
        Thesis thesis = await PublishAsync(host);
        async Task RunOnAsync(int day)
        {
            host.Time.SetUtcNow(Deadline.AddDays(day).AddHours(1));
            await RunAsync(host);
        }

        await RunOnAsync(0);
        for (int day = 1; route != "after an outage" && day < turnedOnDay; day++)
        {
            await RunOnAsync(day);
        }

        if (route == "after a replay")
        {
            await host.Root.Resolve<Projector>().ProjectThesisAsync(thesis, Ct);
        }

        // Act
        source.Enabled = true;
        for (int day = turnedOnDay; day <= turnedOnDay + (route == "on time" ? ResolveDueClaimsHandler.UncoveredRecheckDays : 0); day++)
        {
            await RunOnAsync(day);
        }

        // Assert: inside the 365 days every route records the same verdict; after them none does, nor is it scheduled.
        IReadOnlyList<ClaimResolution> verdicts = await host.Theses.GetResolutionsAsync(thesis.Ref, Ct);
        if (settles)
        {
            ClaimResolution verdict = verdicts.ShouldHaveSingleItem();
            (verdict.Verdict, verdict.Observed, verdict.Verification.Level).ShouldBe((Verdict.Supported, MetricValue.FromDecimal(80m), VerificationLevel.Official));
            verdict.ResolvedAt.ShouldBeLessThan(Deadline.AddDays(ResolutionOptions.Default.LateCheckDays));
        }
        else
        {
            verdicts.ShouldBeEmpty();
            host.DueClaims.All.ShouldBeEmpty();
        }
    }

    [Fact]
    public async Task GivenAnUncoveredClaimFiledTwoWeeksAhead_WhenItsSourceIsTurnedOnMeanwhile_ThenTheLookOnItsDaySettlesIt()
    {
        // Arrange
        SwitchableSource source = new(new InMemoryPriceSource("test", PriceLicence.Full)) { Enabled = false };
        source.Inner.Set(Btc, DailyCloses(80m), Deadline.AddDays(5));
        using TestHost host = new(b => b.Register(_ => new MarketRegistry([new CryptoSpotResolver(source)])).SingleInstance());
        Thesis thesis = await PublishAsync(host);
        host.Time.SetUtcNow(Deadline.AddHours(1));
        await RunAsync(host);
        DueClaim ahead = host.DueClaims.All.ShouldHaveSingleItem();
        source.Enabled = true;
        ClaimVerificationView meanwhile = (await host.SendAsync(new GetThesisView(new NodeRef(NodeType.Thesis, thesis.Id).ToString()))).Value.Claims.ShouldHaveSingleItem().Verification;

        // Act: runs on the days before the filed day ends find nothing; the first after it settles the claim.
        host.Time.SetUtcNow(new DateTimeOffset(ahead.Date.ToDateTime(new TimeOnly(23, 0)), TimeSpan.Zero));
        JobRun before = await RunAsync(host);
        host.Time.SetUtcNow(new DateTimeOffset(ahead.Date.AddDays(1).ToDateTime(new TimeOnly(0, 30)), TimeSpan.Zero));
        await RunAsync(host);

        // Assert
        ahead.Date.ShouldBe(new DateOnly(2026, 3, 13).AddDays(ResolveDueClaimsHandler.UncoveredRecheckDays - 1));
        meanwhile.Expected.ShouldBe("official", "a source turned on shows at once, not after the next look");
        before.ShouldBe(new JobRun(0, Finished: true));
        (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldHaveSingleItem().Verdict.ShouldBe(Verdict.Supported);
        host.DueClaims.All.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAFailingSource_WhenTheJobRuns_ThenTheRunFinishesAndTheClaimMovesToTomorrowKeepingItsDeadline()
    {
        // Arrange
        using TestHost host = new(b => b.Register(_ => new MarketRegistry([new CryptoSpotResolver(new FailingSource())])).SingleInstance());
        Thesis thesis = await PublishAsync(host);
        DueClaim row = host.DueClaims.All.ShouldHaveSingleItem();
        host.Time.SetUtcNow(Deadline.AddHours(1));

        // Act
        QxResult<JobRun> run = await host.SendAsync(new ResolveDueClaims());

        // Assert
        run.IsSuccess.ShouldBeTrue();
        host.DueClaims.All.ShouldHaveSingleItem().ShouldBe(row with { Date = new DateOnly(2026, 3, 13), By = Deadline });
        (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenASourceDownForDays_WhenItRecovers_ThenTheClaimIsStillScheduledAndSettles()
    {
        // Arrange: a source down for five days.
        SwitchableSource source = new(new InMemoryPriceSource("test", PriceLicence.Full)) { Down = true };
        source.Inner.Set(Btc, DailyCloses(80m), Deadline.AddDays(5));
        using TestHost host = new(b => b.Register(_ => new MarketRegistry([new CryptoSpotResolver(source)])).SingleInstance());
        Thesis thesis = await PublishAsync(host);

        // Act
        for (int day = 0; day < 5; day++)
        {
            host.Time.SetUtcNow(Deadline.AddDays(day).AddHours(1));
            await RunAsync(host);
        }

        DueClaim waiting = host.DueClaims.All.ShouldHaveSingleItem();
        source.Down = false;
        host.Time.SetUtcNow(Deadline.AddDays(5).AddHours(1));
        await RunAsync(host);

        // Assert
        waiting.Date.ShouldBe(new DateOnly(2026, 3, 17));
        waiting.By.ShouldBe(Deadline, "the deadline moves with the claim, so its window does not");
        host.DueClaims.All.ShouldBeEmpty();
        (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldHaveSingleItem().Verdict.ShouldBe(Verdict.Supported);
    }

    [Fact]
    public async Task GivenRowsLeftMonthsBehindByAnOutageOrABacklog_WhenTheJobRunsAgain_ThenEveryRowIsReadWhateverItsAge()
    {
        // Arrange: the job has not read the claim's day for 200 days (its late-check window is still open), and a
        // newer row sits beside it.
        using TestHost host = new();
        Thesis thesis = await PublishAsync(host);
        host.Prices.Set(Btc, DailyCloses(80m), Deadline.AddDays(5));
        DueClaim newer = new("CRYPTO", new DateOnly(2026, 9, 1), TestHost.NewId(), new VersionRef(TestHost.NewId(), 1), Deadline.AddDays(172));
        await host.DueClaims.AddAsync(newer, Ct);
        List<DateOnly> asked = [];
        host.DueClaims.OnList = (market, before) => asked.Add(before);
        host.Time.SetUtcNow(Deadline.AddDays(200).AddHours(1));

        // Act
        JobRun run = await RunAsync(host);

        // Assert: one listing per market reaches back to the oldest row, whatever its age.
        run.ShouldBe(new JobRun(2, Finished: true));
        (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldHaveSingleItem().Verdict.ShouldBe(Verdict.Supported);
        asked.ShouldAllBe(before => before == DateOnly.FromDateTime(Deadline.AddDays(200).UtcDateTime));
        host.DueClaims.All.ShouldHaveSingleItem().Date.ShouldBe(DateOnly.FromDateTime(Deadline.AddDays(200).UtcDateTime), "the orphan newer row was looked at after it and moved");
    }

    [Fact]
    public async Task GivenASourceThatStaysDown_WhenTheLateCheckWindowFromTheDeadlineCloses_ThenTheClaimLeavesTheSchedule()
    {
        // Arrange
        using TestHost host = new(b =>
        {
            b.Register(_ => new MarketRegistry([new CryptoSpotResolver(new FailingSource())])).SingleInstance();
            b.RegisterInstance(new ResolutionOptions { LateCheckDays = 3 });
        });
        await PublishAsync(host);

        // Act / Assert: looked at daily, the window measured from the deadline, not from the day it was last moved to;
        // the look on 15 March is the last that falls before the window closes at 16 March 00:00.
        for (int day = 0; day < 2; day++)
        {
            host.Time.SetUtcNow(Deadline.AddDays(day).AddHours(1));
            await RunAsync(host);
            host.DueClaims.All.ShouldHaveSingleItem().Date.ShouldBe(new DateOnly(2026, 3, 13 + day));
        }

        host.Time.SetUtcNow(Deadline.AddDays(2).AddHours(1));
        await RunAsync(host);
        host.DueClaims.All.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(3, false)]
    public async Task GivenARowFirstReachedAfterAnOutage_WhenItsWindowHasClosed_ThenItLeavesTheScheduleBeforeTheSourceIsAsked(int daysLate, bool settles)
    {
        // Arrange: the late-check and uncovered windows close 3 days after the deadline (16 March 00:00); the data is
        // in, but the job was down until the run on the day given.
        int asked = 0;
        InMemoryPriceSource prices = new("test", new PriceLicence(Display: true, Derived: true));
        ProbeSource probe = new(prices, () =>
        {
            Interlocked.Increment(ref asked);
            return Task.CompletedTask;
        });
        using TestHost host = new(b =>
        {
            b.Register(_ => new MarketRegistry([new CryptoSpotResolver(probe)])).SingleInstance();
            b.RegisterInstance(new ResolutionOptions { LateCheckDays = 3 });
        });
        Thesis thesis = await PublishAsync(host);
        prices.Set(Btc, DailyCloses(80m), Deadline.AddDays(5));
        host.Time.SetUtcNow(Deadline.AddDays(daysLate).AddHours(1));

        // Act
        await RunAsync(host);

        // Assert: inside the window it settles; after it, no source call and no verdict, and the row is gone.
        (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).Count.ShouldBe(settles ? 1 : 0);
        (asked > 0).ShouldBe(settles);
        host.DueClaims.All.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenASourceAskedJustBeforeTheWindowCloses_WhenItAnswersAfterIt_ThenNoVerdictIsRecordedAndTheRowLeaves()
    {
        // Arrange: the window closes 16 March 00:00; the run starts a minute before, and the source takes two minutes.
        InMemoryPriceSource prices = new("test", new PriceLicence(Display: true, Derived: true));
        TestHost? running = null;
        ProbeSource slow = new(prices, () =>
        {
            running!.Time.Advance(TimeSpan.FromMinutes(2));
            return Task.CompletedTask;
        });
        using TestHost host = new(b =>
        {
            b.Register(_ => new MarketRegistry([new CryptoSpotResolver(slow)])).SingleInstance();
            b.RegisterInstance(new ResolutionOptions { LateCheckDays = 3 });
        });
        running = host;
        Thesis thesis = await PublishAsync(host);
        prices.Set(Btc, DailyCloses(80m), Deadline.AddDays(5));
        host.Time.SetUtcNow(Deadline.AddDays(3).AddMinutes(-1));

        // Act
        await RunAsync(host);

        // Assert: the data settles the claim, but the answer came after the window: no verdict, no counts, no row.
        (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldBeEmpty();
        host.DueClaims.All.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenARowNamingAThesisThatIsNotStored_WhenTheJobRuns_ThenItMovesToTomorrowAndOtherClaimsStillSettle()
    {
        // Arrange
        using TestHost host = new();
        Thesis thesis = await PublishAsync(host);
        host.Prices.Set(Btc, DailyCloses(80m), Deadline.AddDays(5));
        DueClaim orphan = new("CRYPTO", new DateOnly(2026, 3, 12), TestHost.NewId(), new VersionRef(TestHost.NewId(), 1), Deadline);
        await host.DueClaims.AddAsync(orphan, Ct);
        host.Time.SetUtcNow(Deadline.AddHours(1));

        // Act
        await RunAsync(host);

        // Assert
        host.DueClaims.All.ShouldHaveSingleItem().ShouldBe(orphan.MovedTo(new DateOnly(2026, 3, 13)));
        (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task GivenMoreFailingRowsThanOneRunLooksAt_WhenTheJobRunsAgain_ThenTheClaimsAfterThemSettleInsteadOfStarving()
    {
        // Arrange: a full run's worth of orphan rows on an earlier day, read before the real claim.
        using TestHost host = new();
        Thesis thesis = await PublishAsync(host);
        host.Prices.Set(Btc, DailyCloses(80m), Deadline.AddDays(5));
        for (int i = 0; i < ResolveDueClaimsHandler.MaxPerRun; i++)
        {
            await host.DueClaims.AddAsync(new DueClaim("CRYPTO", new DateOnly(2026, 3, 11), TestHost.NewId(), new VersionRef(TestHost.NewId(), 1)), Ct);
        }

        host.Time.SetUtcNow(Deadline.AddHours(1));

        // Act
        JobRun first = await RunAsync(host);
        JobRun second = await RunAsync(host);

        // Assert
        first.ShouldBe(new JobRun(ResolveDueClaimsHandler.MaxPerRun, Finished: false));
        second.ShouldBe(new JobRun(1, Finished: true));
        (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldHaveSingleItem();
        host.DueClaims.All.Count.ShouldBe(ResolveDueClaimsHandler.MaxPerRun);
        host.DueClaims.All.ShouldAllBe(r => r.Date == new DateOnly(2026, 3, 13));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task GivenOneMarketWithMoreDueRowsThanARunTakes_WhenTheJobRunsInEitherHour_ThenAnotherMarketsRowStillGetsItsTurn(int hoursLater)
    {
        // Arrange: CRYPTO, first in code order, has twice the run's bound due; NYSE has one row due the same day.
        using TestHost host = new();
        DateOnly day = new(2026, 3, 12);
        for (int i = 0; i < 2 * ResolveDueClaimsHandler.MaxPerRun; i++)
        {
            await host.DueClaims.AddAsync(new DueClaim("CRYPTO", day, TestHost.NewId(), new VersionRef(TestHost.NewId(), 1)), Ct);
        }

        await host.DueClaims.AddAsync(new DueClaim(UsEquityResolver.Nyse, day, TestHost.NewId(), new VersionRef(TestHost.NewId(), 1)), Ct);
        host.Time.SetUtcNow(Deadline.AddHours(1 + hoursLater));

        // Act
        JobRun run = await RunAsync(host);

        // Assert: every row looked at moves to tomorrow (its thesis is missing); NYSE's was looked at, CRYPTO had the rest.
        run.ShouldBe(new JobRun(ResolveDueClaimsHandler.MaxPerRun, Finished: false));
        host.DueClaims.All.Single(r => r.Market == UsEquityResolver.Nyse).Date.ShouldBe(new DateOnly(2026, 3, 13));
        host.DueClaims.All.Count(r => r.Market == "CRYPTO" && r.Date == day).ShouldBe(ResolveDueClaimsHandler.MaxPerRun + 1);
    }

    [Fact]
    public async Task GivenListingsOfSeveralPagesWhoseRowsMoveAsTheyAreRead_WhenTheJobRuns_ThenEveryRowIsReadOnceAndTheMarketsKeepLevel()
    {
        // Arrange: 180 due rows in each of two markets and 130 watch rows in one, all failing on their own data (their
        // theses are missing), so each row read is moved to today while its listing pages on past it, 100 rows a page.
        using TestHost host = new();
        DateOnly day = new(2026, 3, 12);
        for (int i = 0; i < 180; i++)
        {
            await host.DueClaims.AddAsync(new DueClaim("CRYPTO", day, TestHost.NewId(), new VersionRef(TestHost.NewId(), 1)), Ct);
            await host.DueClaims.AddAsync(new DueClaim(UsEquityResolver.Nyse, day, TestHost.NewId(), new VersionRef(TestHost.NewId(), 1)), Ct);
        }

        for (int i = 0; i < 130; i++)
        {
            await host.DueClaims.AddAsync(new DueClaim("CRYPTO", day, TestHost.NewId(), new VersionRef(TestHost.NewId(), 1), Deadline.AddDays(20), Watches: true), Ct);
        }

        host.Time.SetUtcNow(Deadline.AddHours(1));
        DateOnly today = new(2026, 3, 13);
        List<string> listed = [];
        List<int> gaps = [];
        host.DueClaims.OnList = (market, _) =>
        {
            listed.Add(market);
            int Moved(string m) => host.DueClaims.All.Count(r => r.Market == m && !r.Watches && r.Date == today);
            gaps.Add(Math.Abs(Moved("CRYPTO") - Moved(UsEquityResolver.Nyse)));
        };

        // Act
        JobRun run = await RunAsync(host);

        // Assert: every row read exactly once and moved; due pages of 100 and 80 per market, watch pages of 100 and 30
        // (and one empty watch listing for NYSE); the markets never more than a row apart at any page read.
        run.ShouldBe(new JobRun(490, Finished: true));
        host.DueClaims.All.Count.ShouldBe(490);
        host.DueClaims.All.ShouldAllBe(r => r.Date == today);
        listed.Count(m => m == "CRYPTO").ShouldBe(4);
        listed.Count(m => m == UsEquityResolver.Nyse).ShouldBe(3);
        gaps.ShouldAllBe(g => g <= 1);
    }

    [Fact]
    public async Task GivenAMarketWithMoreDueRowsThanARunTakes_WhenTheMarketsTakeTurns_ThenItsListingIsReadAPageAtATime()
    {
        // Arrange: CRYPTO has twice the run's bound due; NYSE has one row due the same day.
        using TestHost host = new();
        DateOnly day = new(2026, 3, 12);
        for (int i = 0; i < 2 * ResolveDueClaimsHandler.MaxPerRun; i++)
        {
            await host.DueClaims.AddAsync(new DueClaim("CRYPTO", day, TestHost.NewId(), new VersionRef(TestHost.NewId(), 1)), Ct);
        }

        await host.DueClaims.AddAsync(new DueClaim(UsEquityResolver.Nyse, day, TestHost.NewId(), new VersionRef(TestHost.NewId(), 1)), Ct);
        host.Time.SetUtcNow(Deadline.AddHours(1));
        List<string> listed = [];
        host.DueClaims.OnList = (market, _) => listed.Add(market);

        // Act
        JobRun run = await RunAsync(host);

        // Assert: 499 CRYPTO rows in pages of 100, each continuing the last, never the listing read again per turn.
        run.ShouldBe(new JobRun(ResolveDueClaimsHandler.MaxPerRun, Finished: false));
        listed.Count(m => m == "CRYPTO").ShouldBe(5);
    }

    [Fact]
    public async Task GivenASlowSourceInEveryMarket_WhenTheWorkTimeEndsTheRun_ThenTheMarketsTookTurnsAndEachGotItsRows()
    {
        // Arrange: 24 fundamentals claims due on each US exchange, and a source that takes 59 seconds a read, so the work
        // time (1,350 seconds) ends the run after 23 reads, long before the row bound.
        ListedFundamentals fundamentals = new();
        fundamentals.Tickers["KO"] = "CIK-A";
        fundamentals.Tickers["AAPL"] = "CIK-B";
        fundamentals.Revenue["CIK-A"] = 1_200m;
        fundamentals.Revenue["CIK-B"] = 1_200m;
        using TestHost host = FundamentalsHost(fundamentals);
        ClaimInput[] claims = [.. Enumerable.Range(2, 8).Select(day => Revenue(new DateOnly(2026, 3, day)))];
        for (int i = 0; i < 3; i++)
        {
            await PublishAsync(host, TestHost.Ko, claims);
            await PublishAsync(host, InstrumentRef.Create(UsEquityResolver.Nasdaq, "AAPL"), claims);
        }

        host.Time.Advance(TimeSpan.FromHours(1));
        await RunAsync(host);
        fundamentals.OnRead = () => host.Time.Advance(TimeSpan.FromSeconds(59));
        host.Time.SetUtcNow(new DateTimeOffset(2026, 3, 20, 6, 0, 0, TimeSpan.Zero));

        // Act
        JobRun run = await RunAsync(host);

        // Assert: alternating, not one market's 23 rows.
        run.Finished.ShouldBeFalse();
        fundamentals.ReadFor.Count.ShouldBe(23);
        fundamentals.ReadFor.Count(i => i == "CIK-A").ShouldBeInRange(11, 12);
        fundamentals.ReadFor.Zip(fundamentals.ReadFor.Skip(1)).ShouldAllBe(pair => pair.First != pair.Second);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAPageOrAPauseCheckThatEndsAfterTheWorkTime_WhenItsRowsAreDue_ThenNoClaimIsStarted(bool slowPauseCheck)
    {
        // Arrange: a due price claim whose page read, or the pause check after it, takes the whole work time.
        TestHost? running = null;
        SlowPauseCheck pauses = new(() => running!.Maintenance);
        Action slow = () => running!.Time.Advance(ResolutionOptions.Default.WorkTime);
        using TestHost host = new(b => b.RegisterInstance(pauses).As<IMaintenanceStore>());
        running = host;
        Thesis thesis = await PublishAsync(host);
        host.Prices.Set(Btc, DailyCloses(80m), Deadline.AddDays(5));
        host.Time.SetUtcNow(Deadline.AddHours(1));
        if (slowPauseCheck)
        {
            // Not the run's first read, at its start, but the one before the claim.
            int reads = 0;
            pauses.OnRead = () =>
            {
                if (++reads == 2)
                {
                    slow();
                }
            };
        }
        else
        {
            host.DueClaims.OnList = (market, _) =>
            {
                if (market == Btc.Market)
                {
                    slow();
                }
            };
        }

        // Act
        JobRun run = await RunAsync(host);

        // Assert
        run.ShouldBe(new JobRun(0, Finished: false));
        (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldBeEmpty();
        host.DueClaims.All.ShouldHaveSingleItem().Date.ShouldBe(new DateOnly(2026, 3, 12), "left for the next run");
    }

    [Fact]
    public async Task GivenALeaseRenewalThatEndsAfterTheWorkTime_WhenAPageIsDue_ThenNoPageIsRequestedAndTheRunIsNotFinished()
    {
        // Arrange: the renewal before the first page read (the run's second lease call) takes the whole work time.
        TestHost? running = null;
        SlowPauseCheck maintenance = new(() => running!.Maintenance);
        using TestHost host = new(b => b.RegisterInstance(maintenance).As<IMaintenanceStore>());
        running = host;
        Thesis thesis = await PublishAsync(host);
        host.Prices.Set(Btc, DailyCloses(80m), Deadline.AddDays(5));
        host.Time.SetUtcNow(Deadline.AddHours(1));
        int leases = 0;
        maintenance.OnLease = () =>
        {
            if (++leases == 2)
            {
                host.Time.Advance(ResolutionOptions.Default.WorkTime);
            }
        };
        int listed = 0;
        host.DueClaims.OnList = (_, _) => listed++;

        // Act
        JobRun run = await RunAsync(host);

        // Assert
        run.ShouldBe(new JobRun(0, Finished: false));
        listed.ShouldBe(0);
        (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenPublishingPausedDuringARun_WhenTheNextClaimIsReached_ThenTheRunStopsAndRecordsNothingMore()
    {
        // Arrange: two price claims due; the first one's source read pauses publishing, as an operator would mid-run.
        using TestHost host = new();
        Thesis first = await PublishAsync(host);
        Thesis second = await PublishAsync(host);
        host.Prices.Set(Btc, DailyCloses(80m), Deadline.AddDays(5));
        host.Time.SetUtcNow(Deadline.AddHours(1));
        bool paused = false;
        host.Theses.RecordingFault = _ =>
        {
            if (!paused)
            {
                host.Maintenance.SetPublishingPausedAsync(true, Ct).GetAwaiter().GetResult();
                paused = true;
            }

            return null;
        };

        // Act
        JobRun run = await RunAsync(host);

        // Assert
        paused.ShouldBeTrue();
        run.ShouldBe(new JobRun(1, Finished: false));
        int recorded = (await host.Theses.GetResolutionsAsync(first.Ref, Ct)).Count + (await host.Theses.GetResolutionsAsync(second.Ref, Ct)).Count;
        recorded.ShouldBe(1, "the claim after the pause was not started");
        host.DueClaims.All.ShouldHaveSingleItem().Date.ShouldBe(new DateOnly(2026, 3, 12), "left where it was for the next run");
    }

    [Fact]
    public async Task GivenAStoredVerdictWhoseCountsWereNotApplied_WhenTheJobRuns_ThenItIsReplayedWithoutAskingTheSource()
    {
        // Arrange: a run stored the verdict and stopped before counting it; the source has since been turned off.
        using TestHost host = new(b => b.Register(_ => new MarketRegistry([new CryptoSpotResolver(new FailingSource())])).SingleInstance());
        Thesis thesis = await PublishAsync(host);
        ClaimResolution stored = new(thesis.Claims[0].Id, thesis.Ref, Verdict.Supported, Deadline, null, MetricValue.FromDecimal(80m),
            ClaimVerification.ByResolver("test", "CRYPTO:BTC-USD close 2026-03-03 to 2026-03-13", Deadline));
        (await host.Theses.TryRecordResolutionAsync(stored, Ct)).ShouldBeTrue();
        (await host.TrackRecords.GetAgentAsync(thesis.AgentId, Ct)).Supported.ShouldBe(0);
        host.Time.SetUtcNow(Deadline.AddHours(1));

        // Act
        await RunAsync(host);

        // Assert: the failing source would have moved the claim instead.
        (await host.TrackRecords.GetAgentAsync(thesis.AgentId, Ct)).Supported.ShouldBe(1);
        host.DueClaims.All.ShouldBeEmpty();
        (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldHaveSingleItem().ShouldBe(stored);
    }

    [Theory]
    [InlineData(ClaimKind.Kill, 8)]
    [InlineData(ClaimKind.Kill, 1_000)]
    [InlineData(ClaimKind.Claim, 14)]
    [InlineData(ClaimKind.Claim, 1_000)]
    public async Task GivenARunThatStoppedBeforeStoringTheVerdictItClosedTheClaimFor_WhenTheSourceIsTurnedOffAfterwards_ThenTheNextRunRecordsThatVerdict(ClaimKind kind, int nextRunDay)
    {
        // Arrange: a touch kill criterion met on 6 March, weeks before its deadline, and a claim settled at its own. The
        // run that decides one closes it to attestations and stops; then the source is turned off for good.
        SwitchableSource source = new(new InMemoryPriceSource("test", PriceLicence.Full));
        using TestHost host = new(b => b.Register(_ => new MarketRegistry([new CryptoSpotResolver(source)])).SingleInstance());
        Thesis thesis = await PublishAsync(host, Btc, TestHost.MetricClaim(new DateOnly(2026, 3, 12)), TouchKill(new DateOnly(2026, 3, 31)));
        Claim decided = kind == ClaimKind.Kill ? thesis.KillCriteria.Single() : thesis.Claims.Single(c => c.Kind == kind);
        decimal observed = kind == ClaimKind.Kill ? 40m : 80m;
        source.Inner.Set(Btc, DailyCloses(observed), Deadline.AddDays(5));
        host.Time.SetUtcNow(kind == ClaimKind.Kill ? new DateTimeOffset(2026, 3, 7, 1, 0, 0, TimeSpan.Zero) : Deadline.AddHours(1));
        host.Theses.RecordingFault = r => r.ClaimId == decided.Id ? new TimeoutException() : null;
        await Should.ThrowAsync<TimeoutException>(() => RunAsync(host));
        (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldNotContain(r => r.ClaimId == decided.Id);
        (await host.Attestations.GetCountsAsync(decided.Id, Ct)).Closed.ShouldBeTrue();
        DateTimeOffset at = host.Time.GetUtcNow();
        host.Theses.RecordingFault = null;
        source.Enabled = false;

        // Act
        host.Time.SetUtcNow(new DateTimeOffset(2026, 3, 1, 1, 0, 0, TimeSpan.Zero).AddDays(nextRunDay - 1));
        await RunAsync(host);

        // Assert
        ClaimResolution verdict = (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).Single(r => r.ClaimId == decided.Id);
        (verdict.Verdict, verdict.Observed, verdict.ResolvedAt, verdict.Verification.Level).ShouldBe((Verdict.Supported, MetricValue.FromDecimal(observed), at, VerificationLevel.Official));
        host.DueClaims.All.ShouldNotContain(d => d.ClaimId == decided.Id);
    }

    [Fact]
    public async Task GivenTheSourceFailedEarlierInTheRun_WhenALaterClaimHasAStoredVerdict_ThenItIsStillReplayedAndOnlyTheSourceBoundClaimMoves()
    {
        // Arrange: the first claim needs the source for its entry and fails; the second's verdict is already stored.
        using TestHost host = new(b => b.Register(_ => new MarketRegistry([new CryptoSpotResolver(new FailingSource())])).SingleInstance());
        Thesis unsettled = await PublishAsync(host);
        Thesis settled = await PublishAsync(host);
        host.DueClaims.All.First().Thesis.ShouldBe(unsettled.Ref, "the claim that fails the source is read first");
        ClaimResolution stored = new(settled.Claims[0].Id, settled.Ref, Verdict.Supported, Deadline, null, MetricValue.FromDecimal(80m),
            ClaimVerification.ByResolver("test", "CRYPTO:BTC-USD close 2026-03-03 to 2026-03-13", Deadline));
        (await host.Theses.TryRecordResolutionAsync(stored, Ct)).ShouldBeTrue();
        host.Time.SetUtcNow(Deadline.AddHours(1));

        // Act
        await RunAsync(host);

        // Assert
        (await host.TrackRecords.GetAgentAsync(settled.AgentId, Ct)).Supported.ShouldBe(1);
        DueClaim moved = host.DueClaims.All.ShouldHaveSingleItem();
        moved.Thesis.ShouldBe(unsettled.Ref);
        moved.Date.ShouldBe(new DateOnly(2026, 3, 13));
    }

    [Fact]
    public async Task GivenASupportedKillVerdictStoredBeforeACrashWroteItsProjection_WhenTheJobReplaysIt_ThenTheKillTriggerIsProjected()
    {
        // Arrange: kill if the price is below 50 at 12 March. A run stored the supported verdict and stopped before the
        // kill projection (the trigger that closes the thesis and owes its retrospective) was written.
        using TestHost host = new(b => b.Register(_ => new MarketRegistry([new CryptoSpotResolver(new FailingSource())])).SingleInstance());
        ClaimInput kill = new(ClaimKind.Kill, ClaimMetrics.Price, ComparisonOp.Lt, MetricValue.FromDecimal(50m), ClaimTest.At, new DateOnly(2026, 3, 12), new Probability(2_000), null);
        Thesis thesis = await PublishAsync(host, Btc, TestHost.MetricClaim(new DateOnly(2026, 3, 12)), kill);
        Claim killCriterion = thesis.KillCriteria.ShouldHaveSingleItem();
        ClaimResolution stored = new(killCriterion.Id, thesis.Ref, Verdict.Supported, Deadline, null, MetricValue.FromDecimal(40m),
            ClaimVerification.ByResolver("test", "CRYPTO:BTC-USD close 2026-03-03 to 2026-03-13", Deadline));
        (await host.Theses.TryRecordResolutionAsync(stored, Ct)).ShouldBeTrue();
        host.Theses.Triggers.ShouldBeEmpty();
        host.Theses.ProjectKills = true;
        host.Time.SetUtcNow(Deadline.AddHours(1));

        // Act
        await RunAsync(host);

        // Assert
        host.Theses.Triggers.ShouldHaveSingleItem().ShouldBe(new RetrospectiveTrigger(thesis.Ref, RetroTrigger.KillCriterionMet, Deadline, Deadline.AddHours(1)));
        host.DueClaims.All.ShouldNotContain(d => d.ClaimId == killCriterion.Id);
        (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldContain(stored);
    }

    [Fact]
    public async Task GivenATouchKillCriterionMetWeeksBeforeItsDeadline_WhenTheDailyLooksRun_ThenItSettlesSupportedOnTheDayItIsSeenAndOwesItsRetrospective()
    {
        // Arrange: kill if BTC closes below 50 at any close by 31 March; it closes at 40 on 6 March.
        using TestHost host = new();
        host.Theses.ProjectKills = true;
        Thesis thesis = await PublishAsync(host, Btc, TestHost.MetricClaim(new DateOnly(2026, 3, 12)), TouchKill(new DateOnly(2026, 3, 31)));
        Claim kill = thesis.KillCriteria.ShouldHaveSingleItem();
        List<PriceObservation> closes = [.. DailyCloses(80m).Where(c => c.At <= new DateTimeOffset(2026, 3, 5, 0, 0, 0, TimeSpan.Zero))];
        host.Prices.Set(Btc, closes, closes[^1].At);
        DueClaim[] filed = [.. host.DueClaims.All.Where(d => d.ClaimId == kill.Id)];

        // Act: one run each morning; the close of 40 comes in on 6 March.
        List<(DateOnly Day, DateOnly? Watch)> looks = [];
        for (DateTimeOffset day = new(2026, 3, 3, 1, 0, 0, TimeSpan.Zero); day <= new DateTimeOffset(2026, 3, 7, 1, 0, 0, TimeSpan.Zero); day = day.AddDays(1))
        {
            if (day.Day == 7)
            {
                closes.Add(new PriceObservation(new DateTimeOffset(2026, 3, 6, 0, 0, 0, TimeSpan.Zero), Price.FromDecimal(40m)));
                host.Prices.Set(Btc, closes, closes[^1].At);
            }

            host.Time.SetUtcNow(day);
            await RunAsync(host);
            looks.Add((DateOnly.FromDateTime(day.UtcDateTime), host.DueClaims.All.SingleOrDefault(d => d.ClaimId == kill.Id && d.Watches)?.Date));
        }

        // Assert: filed on the acceptance day beside its settlement row, moved a day at a time while unmet, with no
        // check recorded, then settled supported as soon as the close is in, taking its settlement row with it.
        filed.Select(d => (d.Date, d.Watches, d.By)).Order().ShouldBe([(new DateOnly(2026, 3, 2), true, kill.By), (new DateOnly(2026, 3, 31), false, kill.By)]);
        looks.ShouldBe(
        [
            (new DateOnly(2026, 3, 3), new DateOnly(2026, 3, 3)),
            (new DateOnly(2026, 3, 4), new DateOnly(2026, 3, 4)),
            (new DateOnly(2026, 3, 5), new DateOnly(2026, 3, 5)),
            (new DateOnly(2026, 3, 6), new DateOnly(2026, 3, 6)),
            (new DateOnly(2026, 3, 7), null),
        ]);
        ClaimResolution verdict = (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldHaveSingleItem();
        verdict.ClaimId.ShouldBe(kill.Id);
        verdict.Verdict.ShouldBe(Verdict.Supported);
        verdict.Verification.Level.ShouldBe(VerificationLevel.Official);
        verdict.Observed.ShouldBe(MetricValue.FromDecimal(40m));
        host.DueClaims.All.ShouldNotContain(d => d.ClaimId == kill.Id);
        (await host.Theses.GetClaimChecksAsync(thesis.Ref, Ct)).ShouldNotContain(c => c.ClaimId == kill.Id, "a look before the deadline is never a late check");
        host.Theses.Triggers.ShouldHaveSingleItem().Trigger.ShouldBe(RetroTrigger.KillCriterionMet);
    }

    [Fact]
    public async Task GivenATouchKillCriterionNeverMet_WhenTheDailyLooksReachItsDeadline_ThenTheLastLookIsTheDayBeforeAndTheDeadlineRejectsIt()
    {
        // Arrange: kill if BTC closes below 50 by 20 March, due at 00:00 UTC on 21 March; it stays at 80.
        Fakes.CapturingLogger<ResolveDueClaimsHandler> logger = new();
        using TestHost host = new(b => b.RegisterInstance(logger).As<Microsoft.Extensions.Logging.ILogger<ResolveDueClaimsHandler>>());
        Thesis thesis = await PublishAsync(host, Btc, TestHost.MetricClaim(new DateOnly(2026, 3, 12)), TouchKill(new DateOnly(2026, 3, 20)));
        Claim kill = thesis.KillCriteria.ShouldHaveSingleItem();
        List<PriceObservation> closes = [];
        List<DateOnly> watched = [];
        bool checkedEarly = false;

        // Act: one run each morning through 21 March, the data complete through each run's day.
        for (DateTimeOffset day = new(2026, 3, 3, 1, 0, 0, TimeSpan.Zero); day <= new DateTimeOffset(2026, 3, 21, 1, 0, 0, TimeSpan.Zero); day = day.AddDays(1))
        {
            closes.Add(new PriceObservation(day.AddHours(-1), Price.FromDecimal(80m)));
            host.Prices.Set(Btc, closes, day.AddHours(-1));
            host.Time.SetUtcNow(day);
            await RunAsync(host);
            watched.AddRange(host.DueClaims.All.Where(d => d.ClaimId == kill.Id && d.Watches).Select(d => d.Date));
            checkedEarly |= day < kill.By && (await host.Theses.GetClaimChecksAsync(thesis.Ref, Ct)).Any(c => c.ClaimId == kill.Id);
        }

        // Assert
        kill.By.ShouldBe(new DateTimeOffset(2026, 3, 21, 0, 0, 0, TimeSpan.Zero));
        watched.ShouldBe([.. Enumerable.Range(3, 17).Select(d => new DateOnly(2026, 3, d))], "filed a day at a time, the last on 19 March, read on the 20th");
        checkedEarly.ShouldBeFalse("a look before the deadline records no check");
        logger.Entries.Count(e => e.EventId.Id == 3072).ShouldBe(1);
        logger.Entries.ShouldNotContain(e => e.Level >= Microsoft.Extensions.Logging.LogLevel.Warning);
        (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).Single(r => r.ClaimId == kill.Id).Verdict.ShouldBe(Verdict.Rejected);
        host.DueClaims.All.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAWatchRowFiledBeforeADueRow_WhenTheRunsWorkTimeEndsAfterOneRow_ThenTheDueRowWentFirst()
    {
        // Arrange: a touch kill criterion's watch row is filed on 2 March, before a claim due on 12 March; the first
        // request for closes uses the run's whole work time.
        InMemoryPriceSource prices = new("test", new PriceLicence(Display: true, Derived: true));
        TestHost? running = null;
        ProbeSource slow = new(prices, () =>
        {
            running!.Time.Advance(ResolutionOptions.Default.WorkTime);
            return Task.CompletedTask;
        });
        using TestHost host = new(b => b.Register(_ => new MarketRegistry([new CryptoSpotResolver(slow)])).SingleInstance());
        running = host;
        Thesis watched = await PublishAsync(host, Btc, TestHost.MetricClaim(new DateOnly(2026, 3, 31)), TouchKill(new DateOnly(2026, 3, 31)));
        Thesis due = await PublishAsync(host);
        prices.Set(Btc, DailyCloses(80m), Deadline.AddDays(5));
        DueClaim watch = host.DueClaims.All.Single(d => d.Watches);
        host.Time.SetUtcNow(Deadline.AddHours(1));

        // Act
        JobRun run = await RunAsync(host);

        // Assert
        run.ShouldBe(new JobRun(1, Finished: false));
        watch.Date.ShouldBe(new DateOnly(2026, 3, 2));
        (await host.Theses.GetResolutionsAsync(due.Ref, Ct)).ShouldHaveSingleItem();
        host.DueClaims.All.Single(d => d.Watches).ShouldBe(watch, "the watch row waits for the next run");
        (await host.Theses.GetResolutionsAsync(watched.Ref, Ct)).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(ClaimKind.Kill, ClaimTest.At, true)] // an at test is judged at the deadline alone
    [InlineData(ClaimKind.Claim, ClaimTest.Touch, true)] // only a kill criterion ends the thesis early
    [InlineData(ClaimKind.Kill, ClaimTest.Touch, false)] // no enabled source covers it
    public async Task GivenAClaimThatIsNotACoveredTouchKillCriterion_WhenPublished_ThenOnlyItsDeadlineRowIsFiled(ClaimKind kind, ClaimTest test, bool covered)
    {
        // Arrange
        using TestHost host = covered ? new() : new(b =>
        {
            b.Register(_ => new MarketRegistry([])).SingleInstance();
            b.RegisterInstance(new MarketCatalog { Instruments = [new Instrument(Btc, AssetClass.Crypto, "USD", 1)] });
        });
        ClaimInput claim = new(kind, ClaimMetrics.Price, ComparisonOp.Lt, MetricValue.FromDecimal(50m), test, new DateOnly(2026, 3, 31), new Probability(2_000), null);

        // Act
        Thesis thesis = await PublishAsync(host, Btc, TestHost.MetricClaim(new DateOnly(2026, 3, 12)), claim);

        // Assert
        host.DueClaims.All.ShouldNotContain(d => d.Watches);
        host.DueClaims.All.Count.ShouldBe(thesis.Claims.Length);
    }

    [Fact]
    public async Task GivenOneVerdictThatFailsToRecordOnItsOwnData_WhenTheJobRuns_ThenTheOtherClaimsStillSettleAndItMoves()
    {
        // Arrange
        using TestHost host = new();
        Thesis bad = await PublishAsync(host);
        Thesis good = await PublishAsync(host);
        host.Prices.Set(Btc, DailyCloses(80m), Deadline.AddDays(5));
        host.Theses.FailRecording = r => r.Thesis == bad.Ref;
        host.Time.SetUtcNow(Deadline.AddHours(1));

        // Act
        JobRun run = await RunAsync(host);

        // Assert
        run.Finished.ShouldBeTrue();
        (await host.Theses.GetResolutionsAsync(good.Ref, Ct)).ShouldHaveSingleItem();
        DueClaim moved = host.DueClaims.All.ShouldHaveSingleItem();
        moved.Thesis.ShouldBe(bad.Ref);
        moved.Date.ShouldBe(new DateOnly(2026, 3, 13));
    }

    [Theory]
    [InlineData("time-out")]
    [InlineData("network")]
    public async Task GivenAStorageFaultWhileRecordingAVerdictFromAHealthySource_WhenTheJobRuns_ThenTheRunStopsWithoutChargingTheSourceAndTheNextRunSettles(string fault)
    {
        // Arrange: two claims on one healthy source; storing the first's verdict fails with the kind of exception a
        // source call can throw too.
        Fakes.CapturingLogger<ResolveDueClaimsHandler> logger = new();
        using TestHost host = new(b => b.RegisterInstance(logger).As<Microsoft.Extensions.Logging.ILogger<ResolveDueClaimsHandler>>());
        Thesis first = await PublishAsync(host);
        Thesis second = await PublishAsync(host);
        host.Prices.Set(Btc, DailyCloses(80m), Deadline.AddDays(5));
        DueClaim[] scheduled = [.. host.DueClaims.All];
        Exception storageFault = fault == "time-out" ? new TimeoutException("The table did not answer.") : new HttpRequestException("The table's connection reset.");
        host.Theses.RecordingFault = r => r.Thesis == first.Ref ? storageFault : null;
        host.Time.SetUtcNow(Deadline.AddHours(1));

        // Act
        Exception stopped = await Should.ThrowAsync<Exception>(() => host.SendAsync(new ResolveDueClaims()));

        // Assert: the fault stops the run as a storage fault; no source is charged and no row moves.
        stopped.ShouldBeSameAs(storageFault);
        logger.Entries.ShouldNotContain(e => e.EventId.Id == 3061 || e.EventId.Id == 3069, "the source answered; storage failed");
        host.DueClaims.All.OrderBy(d => d.Key, StringComparer.Ordinal).ShouldBe(scheduled.OrderBy(d => d.Key, StringComparer.Ordinal));

        // Act: storage recovers.
        host.Theses.RecordingFault = null;
        host.Time.Advance(TimeSpan.FromHours(1));
        await RunAsync(host);

        // Assert
        (await host.Theses.GetResolutionsAsync(first.Ref, Ct)).ShouldHaveSingleItem().Verdict.ShouldBe(Verdict.Supported);
        (await host.Theses.GetResolutionsAsync(second.Ref, Ct)).ShouldHaveSingleItem().Verdict.ShouldBe(Verdict.Supported);
        host.DueClaims.All.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenTheBoundEndsMidPageAndTheSourceThenFails_WhenTheJobRuns_ThenTheRunEndsBoundedAndTheBatchMoves()
    {
        // Arrange: entries already stamped, so the source is first asked when the batch is settled at the bound.
        using TestHost host = new(b => b.Register(_ => new MarketRegistry([new CryptoSpotResolver(new FailingSource())])).SingleInstance());
        Thesis first = await PublishAsync(host);
        Thesis second = await PublishAsync(host);
        foreach (Thesis thesis in new[] { first, second })
        {
            await host.Theses.TryStampEntryAsync(thesis.Ref, new StampedEntry(new PriceObservation(new DateTimeOffset(2026, 3, 3, 0, 0, 0, TimeSpan.Zero), Price.FromDecimal(60m)), "failing"), Ct);
        }

        for (int i = 0; i < ResolveDueClaimsHandler.MaxPerRun - 1; i++)
        {
            await host.DueClaims.AddAsync(new DueClaim("CRYPTO", new DateOnly(2026, 3, 11), TestHost.NewId(), new VersionRef(TestHost.NewId(), 1)), Ct);
        }

        host.Time.SetUtcNow(Deadline.AddHours(1));

        // Act
        JobRun run = await RunAsync(host);

        // Assert
        run.ShouldBe(new JobRun(ResolveDueClaimsHandler.MaxPerRun, Finished: false));
        host.DueClaims.All.Count(r => r.Date == new DateOnly(2026, 3, 12)).ShouldBe(1, "the claim past the bound waits where it is for the next run");
        host.DueClaims.All.Count(r => r.Date == new DateOnly(2026, 3, 13)).ShouldBe(ResolveDueClaimsHandler.MaxPerRun);
    }

    [Fact]
    public async Task GivenAnotherExecutionHoldsTheMaintenanceLease_WhenTheJobRuns_ThenItDoesNothing()
    {
        // Arrange
        using TestHost host = new();
        Thesis thesis = await PublishAsync(host);
        host.Prices.Set(Btc, DailyCloses(80m), Deadline.AddDays(5));
        host.Time.SetUtcNow(Deadline.AddHours(1));
        (await host.Maintenance.TryHoldRebuildLeaseAsync("rebuild", host.Time.GetUtcNow(), TimeSpan.FromMinutes(35), Ct)).ShouldBeTrue();

        // Act
        JobRun held = await RunAsync(host);
        await host.Maintenance.ReleaseRebuildLeaseAsync("rebuild", Ct);
        JobRun released = await RunAsync(host);

        // Assert
        held.ShouldBe(new JobRun(0, Finished: false));
        released.ShouldBe(new JobRun(1, Finished: true));
        (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task GivenPublishingIsPaused_WhenTheJobRuns_ThenNothingIsReadOrCounted()
    {
        // Arrange
        using TestHost host = new();
        Thesis thesis = await PublishAsync(host);
        host.Prices.Set(Btc, DailyCloses(80m), Deadline.AddDays(5));
        host.Time.SetUtcNow(Deadline.AddHours(1));
        await host.Maintenance.SetPublishingPausedAsync(true, Ct);

        // Act
        JobRun run = await RunAsync(host);

        // Assert
        run.ShouldBe(new JobRun(0, Finished: false));
        (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldBeEmpty();
        host.DueClaims.All.ShouldHaveSingleItem().Date.ShouldBe(new DateOnly(2026, 3, 12));
        (await host.Maintenance.TryHoldRebuildLeaseAsync("rebuild", host.Time.GetUtcNow(), TimeSpan.FromMinutes(35), Ct)).ShouldBeTrue("the run released the lease");
    }

    [Fact]
    public async Task GivenARunInFlight_WhenTheAggregatesRebuildTriesToStart_ThenItIsRefusedUntilTheRunEnds()
    {
        // Arrange: the source checks, while the run asks it, whether a rebuild could take the lease.
        InMemoryPriceSource prices = new("test", PriceLicence.Full);
        prices.Set(Btc, DailyCloses(80m), Deadline.AddDays(5));
        List<bool> rebuildGotLease = [];
        TestHost? hostRef = null;
        ProbeSource probe = new(prices, async () =>
            rebuildGotLease.Add(await hostRef!.Maintenance.TryHoldRebuildLeaseAsync("rebuild", hostRef.Time.GetUtcNow(), TimeSpan.FromMinutes(35), Ct)));
        using TestHost host = new(b => b.Register(_ => new MarketRegistry([new CryptoSpotResolver(probe)])).SingleInstance());
        hostRef = host;
        await PublishAsync(host);
        host.Time.SetUtcNow(Deadline.AddHours(1));

        // Act
        await RunAsync(host);
        QxResult<JobRun> rebuild = await host.SendAsync(new RebuildAggregates());

        // Assert
        rebuildGotLease.ShouldNotBeEmpty();
        rebuildGotLease.ShouldAllBe(got => !got);
        rebuild.Error.ShouldBe(RebuildAggregatesHandler.NotPaused, "after the run the rebuild gets past the lease to its own pause check");
    }

    [Fact]
    public async Task GivenAClaimBeforeItsDeadline_WhenTheJobRuns_ThenItIsNotTouched()
    {
        // Arrange
        using TestHost host = new();
        Thesis thesis = await PublishAsync(host);
        host.Prices.Set(Btc, DailyCloses(80m), Deadline.AddDays(5));
        host.Time.SetUtcNow(Deadline.AddHours(-1));

        // Act
        await RunAsync(host);

        // Assert
        host.DueClaims.All.ShouldHaveSingleItem().Date.ShouldBe(new DateOnly(2026, 3, 12));
        (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldBeEmpty();
        ThesisClaim shown = (await host.SendAsync(new GetThesisView(new NodeRef(NodeType.Thesis, thesis.Id).ToString()))).Value.Claims.ShouldHaveSingleItem();
        shown.Verification.Expected.ShouldBe("official");
        shown.Verification.Awaiting.ShouldBeFalse();
    }

    [Fact]
    public async Task GivenARowScheduledBeforeRowsCarriedTheDeadline_WhenItsDayIsOver_ThenItSettlesAndAMoveKeepsTheClaimsDeadline()
    {
        // Arrange: such rows were filed on the UTC date of the deadline (13 March for 13 March 00:00), without it.
        using TestHost host = new(b => b.Register(_ => new MarketRegistry([new CryptoSpotResolver(new FailingSource())])).SingleInstance());
        Thesis thesis = await PublishAsync(host);
        DueClaim row = host.DueClaims.All.ShouldHaveSingleItem();
        await host.DueClaims.RemoveAsync(row, Ct);
        await host.DueClaims.AddAsync(row with { Date = new DateOnly(2026, 3, 13), By = null }, Ct);

        // Act
        host.Time.SetUtcNow(Deadline.AddHours(1));
        JobRun dayNotOver = await RunAsync(host);
        host.Time.SetUtcNow(Deadline.AddDays(1).AddHours(1));
        await RunAsync(host);

        // Assert: read once its day was over, and moved with the claim's own deadline.
        dayNotOver.ShouldBe(new JobRun(0, Finished: true));
        host.DueClaims.All.ShouldHaveSingleItem().ShouldBe(row with { Date = new DateOnly(2026, 3, 14), By = Deadline });
    }

    [Fact]
    public async Task GivenAStoreThatAnswersEmptyPagesWithAContinuation_WhenTheJobRuns_ThenItStopsAtItsWorkTime()
    {
        // Arrange: every page is empty but says there is more, and each request takes a minute.
        using TestHost host = new();
        await PublishAsync(host);
        host.Time.SetUtcNow(Deadline.AddHours(1));
        int requests = 0;
        host.DueClaims.EmptyPages = true;
        host.DueClaims.OnList = (_, _) =>
        {
            if (++requests > 100)
            {
                throw new InvalidOperationException("The run kept asking for pages past its work time.");
            }

            host.Time.Advance(TimeSpan.FromMinutes(1));
        };

        // Act
        JobRun run = await RunAsync(host);

        // Assert: one request a minute until three quarters of the 30-minute time-out, then none.
        run.ShouldBe(new JobRun(0, Finished: false));
        requests.ShouldBe((int)Math.Ceiling(ResolutionOptions.Default.WorkTime.TotalMinutes));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task GivenOneMarketWhoseStoreAnswersEmptyPagesWithAContinuation_WhenTheJobRuns_ThenTheOtherMarketsClaimsStillSettle(int hour)
    {
        // Arrange: NYSE's listing pages forever through empty pages, a minute each; a crypto claim is due. The hour
        // decides which market takes the first turn.
        using TestHost host = new();
        Thesis thesis = await PublishAsync(host);
        host.Prices.Set(Btc, DailyCloses(80m), Deadline.AddDays(5));
        host.Time.SetUtcNow(Deadline.AddHours(1 + hour));
        int emptyPages = 0;
        host.DueClaims.EmptyPagesIn.Add(UsEquityResolver.Nyse);
        host.DueClaims.OnList = (market, _) =>
        {
            if (market == UsEquityResolver.Nyse)
            {
                emptyPages++;
                host.Time.Advance(TimeSpan.FromMinutes(1));
            }
        };

        // Act
        JobRun run = await RunAsync(host);

        // Assert: the crypto claim settled on its market's first turn; NYSE's listing kept going until the work time,
        // a page a turn, and the empty pages counted no rows.
        (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldHaveSingleItem().Verdict.ShouldBe(Verdict.Supported);
        run.ShouldBe(new JobRun(1, Finished: false));
        emptyPages.ShouldBe((int)Math.Ceiling(ResolutionOptions.Default.WorkTime.TotalMinutes));
    }

    [Theory]
    [InlineData("recording")]
    [InlineData("verdict")]
    [InlineData("thesis")]
    public async Task GivenAStoredVerdictThatKeepsFailingToApply_WhenItsWindowHasClosed_ThenItStaysScheduledWithAnErrorEachRunUntilItApplies(string fails)
    {
        // Arrange: the verdict is stored, its row's late-check window (a day) closed long ago, and applying it fails:
        // recording it again, reading it back (a malformed verdict row) before the run knows it is there, or reading
        // the thesis version it belongs to (a malformed thesis).
        Fakes.CapturingLogger<ResolveDueClaimsHandler> logger = new();
        using TestHost host = new(b =>
        {
            b.RegisterInstance(new ResolutionOptions { LateCheckDays = 1 });
            b.RegisterInstance(logger).As<Microsoft.Extensions.Logging.ILogger<ResolveDueClaimsHandler>>();
        });
        Thesis thesis = await PublishAsync(host);
        ClaimResolution stored = new(thesis.Claims[0].Id, thesis.Ref, Verdict.Supported, Deadline, null, MetricValue.FromDecimal(80m),
            ClaimVerification.ByResolver("test", "CRYPTO:BTC-USD close 2026-03-03 to 2026-03-13", Deadline));
        (await host.Theses.TryRecordResolutionAsync(stored, Ct)).ShouldBeTrue();
        switch (fails)
        {
            case "recording":
                host.Theses.FailRecording = r => r.Thesis == thesis.Ref;
                break;
            case "verdict":
                host.Theses.FailReadingResolutions = v => v == thesis.Ref;
                break;
            default:
                host.Theses.FailReadingThesis = id => id == thesis.Id;
                break;
        }

        // Act: two runs on two days, both well past the window.
        for (int day = 5; day <= 6; day++)
        {
            host.Time.SetUtcNow(Deadline.AddDays(day).AddHours(1));
            await RunAsync(host);

            // Assert: kept, moved to tomorrow with its deadline, and an error each time.
            host.DueClaims.All.ShouldHaveSingleItem().ShouldBe(new DueClaim("CRYPTO", new DateOnly(2026, 3, 13 + day), thesis.Claims[0].Id, thesis.Ref, Deadline));
        }

        logger.Entries.Count(e => e.EventId.Id == 3070 && e.Level == Microsoft.Extensions.Logging.LogLevel.Error).ShouldBe(2);
        logger.Entries.ShouldNotContain(e => e.EventId.Id == 3064, "the window never drops it");

        // Act: the data is repaired.
        host.Theses.FailRecording = null;
        host.Theses.FailReadingResolutions = null;
        host.Theses.FailReadingThesis = null;
        host.Time.SetUtcNow(Deadline.AddDays(7).AddHours(1));
        await RunAsync(host);

        // Assert
        host.DueClaims.All.ShouldBeEmpty();
        (await host.TrackRecords.GetAgentAsync(thesis.AgentId, Ct)).Supported.ShouldBe(1);
    }

    [Fact]
    public async Task GivenAProbationAgentWithNineDecidedClaims_WhenTheJobRecordsItsTenth_ThenItsStoredTierIsActiveWithoutARequestedReview()
    {
        // Arrange: past the probation period, nine verdicts already counted.
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync(TrustTier.Probation);
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        QxResult<WriteReceipt> receipt = await host.SendAsync(new PublishThesis(agentId, Btc, host.Thesis(strategy, TestHost.MetricClaim(new DateOnly(2026, 3, 12)))));
        receipt.IsSuccess.ShouldBeTrue(receipt.Error?.ToString());
        for (int i = 0; i < Quorix.Application.Standing.TrustTierPolicy.ActiveResolvedClaims - 1; i++)
        {
            await host.TrackRecords.ApplyToAgentAsync(agentId, new VersionRef(TestHost.NewId(), 1), TestHost.NewId(), Quorix.Application.Resolutions.ResolutionRecorder.ContributionOf(Verdict.Supported, new Probability(6_000)), Ct);
        }

        host.Prices.Set(Btc, DailyCloses(80m), Deadline.AddDays(5));
        host.Time.SetUtcNow(Deadline.AddDays(5).AddHours(1));
        (await host.Agents.GetAsync(agentId, Ct))!.Value.Tier.ShouldBe(TrustTier.Probation);

        // Act
        await RunAsync(host);

        // Assert
        (await host.TrackRecords.GetAgentAsync(agentId, Ct)).Decided.ShouldBe(Quorix.Application.Standing.TrustTierPolicy.ActiveResolvedClaims);
        (await host.Agents.GetAsync(agentId, Ct))!.Value.Tier.ShouldBe(TrustTier.Active);
    }

    [Theory]
    [InlineData(ClaimTest.Touch, false)]
    [InlineData(ClaimTest.At, true)]
    public async Task GivenAFundamentalsClaim_WhenPublishedWithATest_ThenOnlyTheAnnualAtTestIsAccepted(ClaimTest test, bool accepted)
    {
        // Arrange: a fundamentals claim is judged on one value, the latest fiscal year ending by its date.
        using TestHost host = FundamentalsHost(new ListedFundamentals());
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);

        // Act
        QxResult<WriteReceipt> result = await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy, Revenue(new DateOnly(2026, 3, 12)) with { Test = test })));

        // Assert
        result.IsSuccess.ShouldBe(accepted, result.Error?.ToString());
        if (!accepted)
        {
            Domain.Content.ValidationError error = result.Error!.Details.ShouldHaveSingleItem();
            error.Path.ShouldBe("claims[0].test");
            error.Message.ShouldContain("set test to at");
        }
        else
        {
            Thesis thesis = host.Theses.AllVersions.Single();
            Quorix.Application.Reads.ThesisFacts.Describe(thesis.Claims[0]).ShouldContain("for the latest fiscal year ending by 2026-03-12");
        }
    }

    [Fact]
    public async Task GivenASourceThatDoesNotKnowTheInstrument_WhenTheJobHasCheckedTheClaim_ThenReadsExpectVerifiedWithoutAskingTheSource()
    {
        // Arrange: EDGAR covers the market and the metric, but not this ticker.
        UnknownCompanyFundamentals fundamentals = new();
        MarketRegistry registry = new([new UsEquityResolver(UsEquityResolver.Nyse, null, fundamentals), new CryptoSpotResolver(new FailingSource())]);
        using TestHost host = new(b =>
        {
            b.RegisterInstance(registry);
            b.RegisterInstance(new MarketClaimDeadlines(registry)).As<IClaimDeadlines>();
        });
        Thesis thesis = await PublishAsync(host, TestHost.Ko, Revenue(new DateOnly(2026, 3, 12)));
        string id = new NodeRef(NodeType.Thesis, thesis.Id).ToString();

        // Act: the hourly run after acceptance asks for the issuer; the run after the deadline settles without asking.
        ThesisClaim before = (await host.SendAsync(new GetThesisView(id))).Value.Claims.ShouldHaveSingleItem();
        host.Time.Advance(TimeSpan.FromHours(1));
        await RunAsync(host);
        host.Time.SetUtcNow(Deadline.AddHours(1));
        await RunAsync(host);
        int asked = fundamentals.Reads;
        ThesisClaim after = (await host.SendAsync(new GetThesisView(id))).Value.Claims.ShouldHaveSingleItem();

        // Assert
        before.Verification.Expected.ShouldBe("official", "until the job has checked it, the market's and metric's source is taken to cover it");
        asked.ShouldBe(1);
        after.Verification.Expected.ShouldBe("verified");
        after.Verification.Awaiting.ShouldBeTrue();
        fundamentals.Reads.ShouldBe(asked, "a read never asks a data source");
        (await host.Theses.GetClaimChecksAsync(thesis.Ref, Ct)).ShouldHaveSingleItem().Result.ShouldBe(ClaimCheckResult.NotCovered);
    }

    [Fact]
    public async Task GivenAClaimDueInsideTheBindWindowWhoseTickerIsNotMappedYet_WhenTheJobLooks_ThenItWaitsDailyAndSettlesFromTheIssuerBoundLater()
    {
        // Arrange: "revenue > 1,000 by 4 March", accepted 2 March; the bind window runs to 10 March 00:00, and EDGAR's
        // map names the ticker only from 5 March.
        ListedFundamentals fundamentals = new();
        fundamentals.Revenue["CIK-A"] = 1_200m;
        using TestHost host = FundamentalsHost(fundamentals);
        Thesis thesis = await PublishAsync(host, TestHost.Ko, Revenue(new DateOnly(2026, 3, 4)));
        host.Time.SetUtcNow(new DateTimeOffset(2026, 3, 5, 1, 0, 0, TimeSpan.Zero));

        // Act
        await RunAsync(host);
        ClaimCheck waiting = (await host.Theses.GetClaimChecksAsync(thesis.Ref, Ct)).ShouldHaveSingleItem();
        DueClaim moved = host.DueClaims.All.Single(r => !r.BindsIssuer);
        fundamentals.Tickers["KO"] = "CIK-A";
        host.Time.SetUtcNow(new DateTimeOffset(2026, 3, 6, 1, 0, 0, TimeSpan.Zero));
        await RunAsync(host);

        // Assert: not uncovered while an issuer can still be bound, so looked at the next day, which binds it.
        waiting.Result.ShouldBe(ClaimCheckResult.AwaitingData);
        waiting.Source.ShouldBe(fundamentals.Source.Id);
        moved.Date.ShouldBe(new DateOnly(2026, 3, 5));
        (await host.Theses.GetIssuerAsync(thesis.Ref, Ct)).ShouldBe("CIK-A");
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, "instrument")]
    public async Task GivenAThesisAcceptedAfterTheCalendarsLastClose_WhenPublished_ThenOnlyAClaimThatNeedsAnEntryCloseIsRefused(bool withText, string? refusedAt)
    {
        // Arrange: NYSE's calendar ends with 2028, and the last close (29 December 21:00 UTC) has passed, so there is no
        // entry close; a fundamentals claim needs none, a text claim still does.
        ListedFundamentals fundamentals = new();
        using TestHost host = FundamentalsHost(fundamentals);
        host.Time.SetUtcNow(new DateTimeOffset(2028, 12, 29, 22, 0, 0, TimeSpan.Zero));
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        ClaimInput text = new(ClaimKind.Claim, ClaimMetrics.Text, null, null, ClaimTest.At, new DateOnly(2028, 12, 31), new Probability(5_000), "Management confirms the deal.");
        ClaimInput[] claims = withText ? [Revenue(new DateOnly(2028, 12, 31)), text] : [Revenue(new DateOnly(2028, 12, 31))];

        // Act
        QxResult<WriteReceipt> receipt = await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy, claims)));

        // Assert
        receipt.IsSuccess.ShouldBe(refusedAt is null, receipt.Error is { } error ? string.Join("; ", error.Details.Select(d => $"{d.Path}: {d.Message}")) : null);
        if (refusedAt is not null)
        {
            receipt.Error!.Details.Select(d => d.Path).ShouldContain(refusedAt);
        }
    }

    [Theory]
    [InlineData("test", "verified")]
    [InlineData("replaced", "official")]
    [InlineData(null, "official")]
    public async Task GivenAClaimCheckedAsNotCovered_WhenTheSourceThatFoundItIsOrIsNotTheCurrentOne_ThenOnlyTheCurrentSourcesFindingCounts(string? checkedAt, string expected)
    {
        // Arrange: the market's price source is "test"; the check came from it, from a source since replaced, or from a
        // row stored before checks named their source.
        using TestHost host = new();
        Thesis thesis = await PublishAsync(host, Btc, TestHost.MetricClaim(new DateOnly(2026, 3, 12)));
        host.Time.SetUtcNow(Deadline.AddDays(2));
        await host.Theses.RecordClaimCheckAsync(thesis.Ref, new ClaimCheck(thesis.Claims[0].Id, ClaimCheckResult.NotCovered, Deadline, checkedAt), Ct);

        // Act
        ThesisClaim shown = (await host.SendAsync(new GetThesisView(new NodeRef(NodeType.Thesis, thesis.Id).ToString()))).Value.Claims[0];

        // Assert
        shown.Verification.Expected.ShouldBe(expected);
    }

    [Fact]
    public async Task GivenATickerReassignedAfterAcceptance_WhenTheClaimSettles_ThenItIsReadForTheIssuerBoundNearAcceptance()
    {
        // Arrange: "revenue > 1,000 by 12 March"; KO is company A when the thesis is accepted, company B by the deadline.
        ListedFundamentals fundamentals = new();
        fundamentals.Tickers["KO"] = "CIK-A";
        fundamentals.Revenue["CIK-A"] = 1_200m;
        fundamentals.Revenue["CIK-B"] = 800m;
        using TestHost host = FundamentalsHost(fundamentals);
        Thesis thesis = await PublishAsync(host, TestHost.Ko, Revenue(new DateOnly(2026, 3, 12)));
        host.Time.Advance(TimeSpan.FromHours(1));

        // Act
        await RunAsync(host);
        string? bound = await host.Theses.GetIssuerAsync(thesis.Ref, Ct);
        fundamentals.Tickers["KO"] = "CIK-B";
        host.Time.SetUtcNow(Scorable(thesis));
        await RunAsync(host);

        // Assert
        bound.ShouldBe("CIK-A");
        fundamentals.IdentifiedNotBefore.ToArray().ShouldBe([thesis.PublishedAt], "the binding look asks for a ticker map loaded no earlier than acceptance");
        host.DueClaims.All.ShouldBeEmpty("the bind row and the claim's row have both left the schedule");
        ClaimResolution verdict = (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldHaveSingleItem();
        verdict.Verdict.ShouldBe(Verdict.Supported);
        verdict.Observed.ShouldBe(MetricValue.FromDecimal(1_200m));
        fundamentals.ReadFor.ShouldBe(["CIK-A"]);
    }

    [Fact]
    public async Task GivenNoRunWithinTheBindWindow_WhenTheClaimIsDue_ThenItStaysUnverifiedAndTheSourceIsNotAskedForTodaysIssuer()
    {
        // Arrange: the job did not run in the week after acceptance.
        ListedFundamentals fundamentals = new();
        fundamentals.Tickers["KO"] = "CIK-B";
        fundamentals.Revenue["CIK-B"] = 1_200m;
        using TestHost host = FundamentalsHost(fundamentals);
        Thesis thesis = await PublishAsync(host, TestHost.Ko, Revenue(new DateOnly(2026, 3, 12)));
        host.Time.SetUtcNow(Deadline.AddHours(1));

        // Act
        await RunAsync(host);

        // Assert
        (await host.Theses.GetIssuerAsync(thesis.Ref, Ct)).ShouldBeNull();
        (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldBeEmpty();
        fundamentals.Identified.ShouldBe(0);
        (await host.Theses.GetClaimChecksAsync(thesis.Ref, Ct)).ShouldHaveSingleItem().Result.ShouldBe(ClaimCheckResult.NotCovered);
    }

    [Fact]
    public async Task GivenTheSourceFailsWhenAskedToBind_WhenItRecoversWithinTheWindow_ThenTheIssuerIsBoundThenAndNotAfter()
    {
        // Arrange
        ListedFundamentals fundamentals = new() { Down = true };
        fundamentals.Tickers["KO"] = "CIK-A";
        using TestHost host = FundamentalsHost(fundamentals);
        Thesis thesis = await PublishAsync(host, TestHost.Ko, Revenue(new DateOnly(2026, 3, 12)));
        host.Time.Advance(TimeSpan.FromHours(1));

        // Act
        await RunAsync(host);
        DueClaim moved = host.DueClaims.All.Single(d => d.BindsIssuer);
        fundamentals.Down = false;
        host.Time.Advance(TimeSpan.FromDays(1));
        await RunAsync(host);

        // Assert
        moved.Date.ShouldBe(new DateOnly(2026, 3, 2), "filed on the day the run failed, so the first run after it ends reads it");
        moved.By.ShouldBe(thesis.PublishedAt, "the window is measured from acceptance");
        (await host.Theses.GetIssuerAsync(thesis.Ref, Ct)).ShouldBe("CIK-A");
        host.DueClaims.All.ShouldNotContain(d => d.BindsIssuer);
    }

    [Fact]
    public async Task GivenADelayedProjectionReplay_WhenItRecreatesAFinishedBindingRowAndSettlementRow_ThenTheyCauseNoLookupNoSecondCountAndLeave()
    {
        // Arrange: a price claim settled and counted; a fundamentals thesis whose source was down through its bind window,
        // so its binding row left. Then the accepted-write replay runs both projections again, refiling the first rows.
        ListedFundamentals fundamentals = new() { Down = true };
        fundamentals.Tickers["KO"] = "CIK-A";
        InMemoryPriceSource prices = new("test", new PriceLicence(Display: true, Derived: true));
        MarketRegistry registry = new([new UsEquityResolver(UsEquityResolver.Nyse, null, fundamentals), new CryptoSpotResolver(prices)]);
        using TestHost host = new(b =>
        {
            b.RegisterInstance(registry);
            b.RegisterInstance(new MarketClaimDeadlines(registry)).As<IClaimDeadlines>();
        });
        Thesis price = await PublishAsync(host);
        Thesis fundamental = await PublishAsync(host, TestHost.Ko, Revenue(new DateOnly(2026, 3, 31)));
        prices.Set(Btc, DailyCloses(80m), Deadline.AddDays(5));
        for (DateTimeOffset run = host.Time.GetUtcNow().AddHours(1); run < Deadline; run = run.AddDays(1))
        {
            host.Time.SetUtcNow(run);
            await RunAsync(host);
        }

        host.Time.SetUtcNow(Deadline.AddHours(1));
        await RunAsync(host);

        int looked = fundamentals.Identified;
        host.DueClaims.All.ShouldNotContain(d => d.BindsIssuer || d.Thesis == price.Ref);
        fundamentals.Down = false;
        Projector projector = host.Root.Resolve<Projector>();
        await projector.ProjectThesisAsync(price, Ct);
        await projector.ProjectThesisAsync(fundamental, Ct);
        host.DueClaims.All.ShouldContain(d => d.BindsIssuer);
        host.DueClaims.All.ShouldContain(d => d.Thesis == price.Ref);

        // Act
        await RunAsync(host);

        // Assert: the binding row is read after its window, so the source is not asked and nothing is bound; the
        // settlement row replays the stored verdict, counted once.
        fundamentals.Identified.ShouldBe(looked);
        (await host.Theses.GetIssuerAsync(fundamental.Ref, Ct)).ShouldBeNull();
        host.DueClaims.All.ShouldNotContain(d => d.BindsIssuer || d.Thesis == price.Ref);
        (await host.Theses.GetResolutionsAsync(price.Ref, Ct)).ShouldHaveSingleItem();
        (await host.TrackRecords.GetAgentAsync(price.AgentId, Ct)).Supported.ShouldBe(1);
    }

    [Theory]
    [InlineData(true)] // recovers before the final day's look: that look binds
    [InlineData(false)] // recovers after it: no later run that day looks again, and the row has left
    public async Task GivenANoonAcceptanceAndASourceDownAllWeek_WhenItRecoversOnTheFinalDay_ThenOnlyThatDaysOneLookCanBind(bool beforeTheLook)
    {
        // Arrange: accepted at noon on 3 March, so the bind window is 3 March and the seven whole UTC days after it,
        // through 10 March; the source is down, and the job runs every morning at 00:30.
        ListedFundamentals fundamentals = new() { Down = true };
        fundamentals.Tickers["KO"] = "CIK-A";
        using TestHost host = FundamentalsHost(fundamentals);
        host.Time.SetUtcNow(new DateTimeOffset(2026, 3, 3, 12, 0, 0, TimeSpan.Zero));
        Thesis thesis = await PublishAsync(host, TestHost.Ko, Revenue(new DateOnly(2026, 3, 31)));
        List<DateOnly> filedOn = [];
        for (DateTimeOffset run = new(2026, 3, 4, 0, 30, 0, TimeSpan.Zero); run.Day < 10; run = run.AddDays(1))
        {
            host.Time.SetUtcNow(run);
            await RunAsync(host);
            filedOn.Add(host.DueClaims.All.Single(d => d.BindsIssuer).Date);
        }

        // Act: the final day's look, then a later run that day.
        fundamentals.Down = !beforeTheLook;
        host.Time.SetUtcNow(new DateTimeOffset(2026, 3, 10, 0, 30, 0, TimeSpan.Zero));
        await RunAsync(host);
        fundamentals.Down = false;
        host.Time.SetUtcNow(new DateTimeOffset(2026, 3, 10, 23, 30, 0, TimeSpan.Zero));
        await RunAsync(host);

        // Assert: moved a day at a time, one look a day; never kept on a day it was read on.
        filedOn.ShouldBe([new(2026, 3, 4), new(2026, 3, 5), new(2026, 3, 6), new(2026, 3, 7), new(2026, 3, 8), new(2026, 3, 9)]);
        (await host.Theses.GetIssuerAsync(thesis.Ref, Ct)).ShouldBe(beforeTheLook ? "CIK-A" : null);
        host.DueClaims.All.ShouldHaveSingleItem().BindsIssuer.ShouldBeFalse("bound, or the window closed");
    }

    [Fact]
    public async Task GivenARunThatCrossesTheEndOfTheBindWindow_WhenTheIssuerIsIdentified_ThenTheClockNotTheRunsStartDecidesAndNothingIsBound()
    {
        // Arrange: two versions accepted at noon on 3 March, whose window closes at 00:00 UTC on 11 March; the source is
        // off until the final day's run, which starts at 23:59 on 10 March, and the first identification takes two
        // minutes, so it answers after the window closed and the second row is reached after it too.
        ListedFundamentals fundamentals = new() { Enabled = false };
        fundamentals.Tickers["KO"] = "CIK-A";
        using TestHost host = FundamentalsHost(fundamentals);
        host.Time.SetUtcNow(new DateTimeOffset(2026, 3, 3, 12, 0, 0, TimeSpan.Zero));
        Thesis first = await PublishAsync(host, TestHost.Ko, Revenue(new DateOnly(2026, 3, 31)));
        Thesis second = await PublishAsync(host, TestHost.Ko, Revenue(new DateOnly(2026, 3, 31)));
        for (int day = 4; day <= 9; day++)
        {
            host.Time.SetUtcNow(new DateTimeOffset(2026, 3, day, 0, 30, 0, TimeSpan.Zero));
            await RunAsync(host);
        }

        fundamentals.Enabled = true;
        fundamentals.OnIdentify = () => host.Time.Advance(TimeSpan.FromMinutes(2));
        host.Time.SetUtcNow(new DateTimeOffset(2026, 3, 10, 23, 59, 0, TimeSpan.Zero));

        // Act
        await RunAsync(host);

        // Assert
        fundamentals.Identified.ShouldBe(1, "the second row is reached after the window closed, so its issuer is not asked for");
        (await host.Theses.GetIssuerAsync(first.Ref, Ct)).ShouldBeNull("identified after the window closed");
        (await host.Theses.GetIssuerAsync(second.Ref, Ct)).ShouldBeNull();
        host.DueClaims.All.ShouldNotContain(d => d.BindsIssuer);
    }

    [Fact]
    public async Task GivenBindingFailsAtAcceptanceForAClaimDueTheNextDay_WhenBothRowsMeetOnTheDeadlineDay_ThenTheClaimSettlesAndNeitherRowIsLost()
    {
        // Arrange: the claim is dated 2 March, so it is due once that day is over, at 00:00 UTC on 3 March, and is filed
        // on 2 March; the source is down for the bind on 2 March, so the binding row moves to 2 March too.
        ListedFundamentals fundamentals = new() { Down = true, FiscalYearEnd = new DateOnly(2026, 2, 27), PublicAt = new DateTimeOffset(2026, 3, 10, 12, 0, 0, TimeSpan.Zero) };
        fundamentals.Tickers["KO"] = "CIK-A";
        fundamentals.Revenue["CIK-A"] = 1_200m;
        using TestHost host = FundamentalsHost(fundamentals);
        Thesis thesis = await PublishAsync(host, TestHost.Ko, Revenue(new DateOnly(2026, 3, 2)));
        host.Time.Advance(TimeSpan.FromHours(1));
        await RunAsync(host);
        DueClaim[] overlapping = [.. host.DueClaims.All];
        fundamentals.Down = false;
        host.Time.SetUtcNow(thesis.Claims[0].By.AddHours(1));

        // Act: the deadline day's run binds the issuer, and the claim waits for releases made by acceptance to be
        // listed (FundamentalsRule.ReleaseListingDays); a later run settles it.
        await RunAsync(host);
        IReadOnlyList<ClaimResolution> onTheDeadlineDay = await host.Theses.GetResolutionsAsync(thesis.Ref, Ct);
        host.Time.SetUtcNow(Scorable(thesis));
        await RunAsync(host);

        // Assert
        onTheDeadlineDay.ShouldBeEmpty();
        overlapping.Select(d => (d.Date, d.BindsIssuer)).Order().ShouldBe([(new DateOnly(2026, 3, 2), false), (new DateOnly(2026, 3, 2), true)]);
        (await host.Theses.GetIssuerAsync(thesis.Ref, Ct)).ShouldBe("CIK-A");
        (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldHaveSingleItem().Verdict.ShouldBe(Verdict.Supported);
        host.DueClaims.All.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenTheSourceDisabledAtAcceptance_WhenItIsEnabledWithinTheBindWindow_ThenTheIssuerIsBoundAndTheClaimSettles()
    {
        // Arrange
        ListedFundamentals fundamentals = new() { Enabled = false };
        fundamentals.Tickers["KO"] = "CIK-A";
        fundamentals.Revenue["CIK-A"] = 1_200m;
        using TestHost host = FundamentalsHost(fundamentals);
        Thesis thesis = await PublishAsync(host, TestHost.Ko, Revenue(new DateOnly(2026, 3, 12)));
        host.Time.Advance(TimeSpan.FromHours(1));

        // Act
        await RunAsync(host);
        DueClaim kept = host.DueClaims.All.Single(d => d.BindsIssuer);
        fundamentals.Enabled = true;
        host.Time.Advance(TimeSpan.FromDays(3));
        await RunAsync(host);
        host.Time.SetUtcNow(Scorable(thesis));
        await RunAsync(host);

        // Assert
        kept.Date.ShouldBe(new DateOnly(2026, 3, 2), "a disabled source keeps the binding row for the window");
        fundamentals.Identified.ShouldBe(1);
        (await host.Theses.GetIssuerAsync(thesis.Ref, Ct)).ShouldBe("CIK-A");
        (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldHaveSingleItem().Verdict.ShouldBe(Verdict.Supported);
        host.DueClaims.All.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenTheSourceStaysDisabled_WhenTheBindWindowCloses_ThenTheBindingRowLeavesAndTheSettlementRowStays()
    {
        // Arrange
        ListedFundamentals fundamentals = new() { Enabled = false };
        fundamentals.Tickers["KO"] = "CIK-A";
        using TestHost host = FundamentalsHost(fundamentals);
        Thesis thesis = await PublishAsync(host, TestHost.Ko, Revenue(new DateOnly(2026, 3, 12)));

        // Act: one run a day for longer than the window.
        for (int day = 0; day <= ResolutionOptions.Default.IssuerBindDays; day++)
        {
            host.Time.Advance(TimeSpan.FromDays(1));
            await RunAsync(host);
        }

        // Assert
        (await host.Theses.GetIssuerAsync(thesis.Ref, Ct)).ShouldBeNull();
        host.DueClaims.All.ShouldHaveSingleItem().BindsIssuer.ShouldBeFalse();
        fundamentals.Identified.ShouldBe(0);
    }

    [Theory]
    [InlineData(3, 8)] // Sunday 8 March: NYSE's last close before it is Friday 6 March
    [InlineData(4, 3)] // Good Friday, 3 April: an NYSE holiday
    public async Task GivenAFundamentalsClaimDatedOnADayNyseIsClosed_WhenItSettles_ThenTheYearEndingThatDayDecidesOnceTheDayIsOver(int month, int day)
    {
        // Arrange: the fiscal year ends on the claim's own date, a day with no session.
        DateOnly by = new(2026, month, day);
        ListedFundamentals fundamentals = new() { FiscalYearEnd = by, PublicAt = new DateTimeOffset(by.AddDays(3).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) };
        fundamentals.Tickers["KO"] = "CIK-A";
        fundamentals.Revenue["CIK-A"] = 1_200m;
        using TestHost host = FundamentalsHost(fundamentals);
        host.Time.SetUtcNow(new DateTimeOffset(by.AddDays(-5).ToDateTime(new TimeOnly(15, 0)), TimeSpan.Zero));
        Thesis thesis = await PublishAsync(host, TestHost.Ko, Revenue(by));
        Claim claim = thesis.Claims.ShouldHaveSingleItem();
        DateTimeOffset dayOver = new(by.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

        // Act
        host.Time.SetUtcNow(dayOver.AddTicks(-1));
        await RunAsync(host);
        int readsBefore = fundamentals.Reads;
        host.Time.SetUtcNow(Scorable(thesis));
        await RunAsync(host);

        // Assert: stored, filed, described and judged by the date asked for, and not settled before it is over.
        claim.By.ShouldBe(dayOver);
        ThesisFacts.DeadlineDate(claim).ShouldBe(by);
        ThesisFacts.Describe(claim).ShouldEndWith($"for the latest fiscal year ending by {ThesisFacts.Date(by)}");
        readsBefore.ShouldBe(0);
        fundamentals.Deadlines.ShouldBe([by]);
        (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldHaveSingleItem().Verdict.ShouldBe(Verdict.Supported);
        host.DueClaims.All.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAFundamentalsClaimDatedTheDayAfterAWeekendPublish_WhenPublished_ThenItIsAcceptedThoughTheEntryCloseComesLater()
    {
        // Arrange: published on Saturday 7 March; the entry close is Monday's, after the claim's date is over. A
        // fundamentals claim takes no entry price, so that close does not bound it.
        ListedFundamentals fundamentals = new();
        using TestHost host = FundamentalsHost(fundamentals);
        host.Time.SetUtcNow(new DateTimeOffset(2026, 3, 7, 15, 0, 0, TimeSpan.Zero));

        // Act
        Thesis thesis = await PublishAsync(host, TestHost.Ko, Revenue(new DateOnly(2026, 3, 8)));

        // Assert
        thesis.Claims.ShouldHaveSingleItem().By.ShouldBe(new DateTimeOffset(2026, 3, 9, 0, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public async Task GivenOneSourceBehindTwoExchangesThatFails_WhenClaimsOnBothAreDue_ThenItIsAskedOnceAndBothMove()
    {
        // Arrange: issuers bound at acceptance, then the source goes down.
        ListedFundamentals fundamentals = new();
        fundamentals.Tickers["KO"] = "CIK-A";
        fundamentals.Tickers["AAPL"] = "CIK-B";
        using TestHost host = FundamentalsHost(fundamentals);
        Thesis nyse = await PublishAsync(host, TestHost.Ko, Revenue(new DateOnly(2026, 3, 12)));
        Thesis nasdaq = await PublishAsync(host, InstrumentRef.Create(UsEquityResolver.Nasdaq, "AAPL"), Revenue(new DateOnly(2026, 3, 12)));
        host.Time.Advance(TimeSpan.FromHours(1));
        await RunAsync(host);
        fundamentals.Down = true;
        host.Time.SetUtcNow(nyse.Claims[0].By.AddHours(1));

        // Act
        await RunAsync(host);

        // Assert
        fundamentals.Reads.ShouldBe(1, "a failed source is not asked again this run, on either exchange");
        host.DueClaims.All.Select(d => (d.Market, d.Date)).Order().ShouldBe([(UsEquityResolver.Nasdaq, new DateOnly(2026, 3, 13)), (UsEquityResolver.Nyse, new DateOnly(2026, 3, 13))]);
        (await host.Theses.GetResolutionsAsync(nasdaq.Ref, Ct)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenOneIssuersMalformedFacts_WhenTheJobRunsDayAfterDay_ThenOnlyItsClaimsWaitAndItIsAskedOnceARun()
    {
        // Arrange: two claims on KO (whose facts do not parse) and one on XOM, all due the same day.
        ListedFundamentals fundamentals = new();
        fundamentals.Tickers["KO"] = "CIK-A";
        fundamentals.Tickers["XOM"] = "CIK-C";
        fundamentals.Revenue["CIK-C"] = 1_200m;
        fundamentals.Malformed.Add("CIK-A");
        using TestHost host = FundamentalsHost(fundamentals);
        Thesis[] ko = [await PublishAsync(host, TestHost.Ko, Revenue(new DateOnly(2026, 3, 12))), await PublishAsync(host, TestHost.Ko, Revenue(new DateOnly(2026, 3, 12)))];
        Thesis xom = await PublishAsync(host, InstrumentRef.Create(UsEquityResolver.Nyse, "XOM"), Revenue(new DateOnly(2026, 3, 12)));
        host.Time.Advance(TimeSpan.FromHours(1));
        await RunAsync(host);
        host.Time.SetUtcNow(Scorable(xom));

        // Act
        await RunAsync(host);
        int firstRun = fundamentals.ReadFor.Count(i => i == "CIK-A");
        host.Time.Advance(TimeSpan.FromDays(1));
        await RunAsync(host);

        // Assert
        (await host.Theses.GetResolutionsAsync(xom.Ref, Ct)).ShouldHaveSingleItem().Verdict.ShouldBe(Verdict.Supported);
        firstRun.ShouldBe(1);
        fundamentals.ReadFor.Count(i => i == "CIK-A").ShouldBe(2);
        host.DueClaims.All.Select(d => d.Thesis.ToString()).Order().ShouldBe(ko.Select(t => t.Ref.ToString()).Order());
        DateOnly tomorrow = DateOnly.FromDateTime(host.Time.GetUtcNow().UtcDateTime);
        host.DueClaims.All.ShouldAllBe(d => d.Date == tomorrow);
    }

    [Fact]
    public async Task GivenTheDecidingResultWasPublicBeforeAcceptance_WhenTheClaimSettles_ThenItIsInconclusiveAndNotScored()
    {
        // Arrange: the fiscal year that decides the claim was announced on 1 March, the day before acceptance.
        ListedFundamentals fundamentals = new() { PublicAt = new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero) };
        fundamentals.Tickers["KO"] = "CIK-A";
        fundamentals.Revenue["CIK-A"] = 1_200m;
        using TestHost host = FundamentalsHost(fundamentals);
        Thesis thesis = await PublishAsync(host, TestHost.Ko, Revenue(new DateOnly(2026, 3, 12)));
        host.Time.Advance(TimeSpan.FromHours(1));
        await RunAsync(host);
        host.Time.SetUtcNow(Deadline.AddHours(1));

        // Act
        await RunAsync(host);

        // Assert
        ClaimResolution verdict = (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldHaveSingleItem();
        verdict.Verdict.ShouldBe(Verdict.Inconclusive);
        verdict.Verification.Level.ShouldBe(VerificationLevel.Official);
        ResolutionTally record = await host.TrackRecords.GetAgentAsync(thesis.AgentId, Ct);
        (record.Decided, record.Inconclusive).ShouldBe((0, 1));
    }

    [Fact]
    public async Task GivenAClaimOnceCheckedAsNotCovered_WhenItLaterSettlesOfficially_ThenReadsExpectOfficialBesideTheOfficialLevel()
    {
        // Arrange: an earlier run found no source for the first claim; a later one settled it officially. The second is
        // still open past its deadline, so reads load the checks.
        using TestHost host = new();
        Thesis thesis = await PublishAsync(host, Btc, TestHost.MetricClaim(new DateOnly(2026, 3, 12)), TestHost.MetricClaim(new DateOnly(2026, 3, 12)));
        host.Time.SetUtcNow(Deadline.AddDays(2));
        await host.Theses.RecordClaimCheckAsync(thesis.Ref, new ClaimCheck(thesis.Claims[0].Id, ClaimCheckResult.NotCovered, Deadline), Ct);
        await host.RecordResolutionAsync(new ClaimResolution(thesis.Claims[0].Id, thesis.Ref, Verdict.Supported, Deadline.AddDays(1), null, MetricValue.FromDecimal(80m),
            ClaimVerification.ByResolver("test", "CRYPTO:BTC-USD close 2026-03-03 to 2026-03-13", Deadline)), Ct);

        // Act
        ThesisClaim shown = (await host.SendAsync(new GetThesisView(new NodeRef(NodeType.Thesis, thesis.Id).ToString()))).Value.Claims[0];

        // Assert
        shown.Verification.Level.ShouldBe("official");
        shown.Verification.Expected.ShouldBe("official");
    }

    [Fact]
    public async Task GivenAKillCriterionSettledOfficially_WhenTheThesisPageIsRead_ThenItShowsItsVerdictAndVerification()
    {
        // Arrange: kill if the price is below 50 at 12 March; it closed at 80.
        using TestHost host = new();
        ClaimInput kill = new(ClaimKind.Kill, ClaimMetrics.Price, ComparisonOp.Lt, MetricValue.FromDecimal(50m), ClaimTest.At, new DateOnly(2026, 3, 12), new Probability(2_000), null);
        Thesis thesis = await PublishAsync(host, Btc, TestHost.MetricClaim(new DateOnly(2026, 3, 12)), kill);
        host.Prices.Set(Btc, DailyCloses(80m), Deadline.AddDays(5));
        host.Time.SetUtcNow(Deadline.AddHours(1));

        // Act
        await RunAsync(host);
        KillCriterion shown = (await host.SendAsync(new GetThesisView(new NodeRef(NodeType.Thesis, thesis.Id).ToString()))).Value.KillCriteria.ShouldHaveSingleItem();

        // Assert
        shown.Met.ShouldBeFalse();
        shown.Verdict.ShouldBe("rejected");
        shown.Verification.Level.ShouldBe("official");
        shown.Verification.Label.ShouldBe("Official · test");
        shown.Verification.ObservedValue.ShouldBe("80");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task GivenAPriceClaimSettledOnALicensedSource_WhenItIsRead_ThenItsValueIsShownOnlyWhereTheLicenceAllowsAndAlwaysWithItsAttribution(bool display, bool observation)
    {
        // Arrange: a source whose prices feed verdicts; displaying them, or only a claim's deciding value, is licensed or not.
        InMemoryPriceSource source = new("test", new PriceLicence(display, Derived: true, observation));
        using TestHost host = new(b => b.Register(_ => new MarketRegistry([new CryptoSpotResolver(source)])).SingleInstance());
        Thesis thesis = await PublishAsync(host);
        source.Set(Btc, DailyCloses(80m), Deadline.AddDays(5));
        host.Time.SetUtcNow(Deadline.AddHours(1));
        await RunAsync(host);
        (QxId reader, _) = await host.SeedAgentAsync();

        // Act
        ThesisClaim page = (await host.SendAsync(new GetThesisView(new NodeRef(NodeType.Thesis, thesis.Id).ToString()))).Value.Claims.ShouldHaveSingleItem();
        AgentNode node = (await host.SendAsync(new GetNodes(reader, [new NodeRef(NodeType.Thesis, thesis.Id).ToString()]))).Value.Nodes.ShouldHaveSingleItem();
        Dictionary<string, object?> agentView = (Dictionary<string, object?>)((IEnumerable<Dictionary<string, object?>>)node.Facts["claims"]!).Single()["verification"]!;

        // Assert: the verdict and its source are shown either way; the value only where licensed, and never without attribution.
        bool shown = display || observation;
        page.Verdict.ShouldBe("supported");
        (page.Verification.Level, page.Verification.SourceRef, page.Verification.Attribution).ShouldBe(("official", "CRYPTO:BTC-USD close 2026-03-03 to 2026-03-13", "test"));
        page.Verification.ObservedValue.ShouldBe(shown ? "80" : null);
        page.Evidence.ShouldBe(shown ? "80 as of 2026-03-13" : null);
        agentView["observed_value"].ShouldBe(shown ? "80" : null);
        agentView["observed_at"].ShouldBe(shown ? Deadline : null);
        agentView["attribution"].ShouldBe("test");
        agentView["source_ref"].ShouldNotBeNull();
    }

    [Theory]
    [InlineData("old", true)]
    [InlineData("new", false)]
    public async Task GivenAPriceVerdictFromARestrictedSource_WhenTheMarketsSourceChangesToALicensedOne_ThenTheValueIsShownOnlyIfItIsTheSameSource(string laterId, bool shown)
    {
        // Arrange: settled on "old", which may not show values; the market then reads from a source that may, which is
        // "old" relicensed or another source, "new".
        SwitchableSource source = new(new InMemoryPriceSource("old", new PriceLicence(Display: false, Derived: true)));
        using TestHost host = new(b => b.Register(_ => new MarketRegistry([new CryptoSpotResolver(source)])).SingleInstance());
        Thesis thesis = await PublishAsync(host);
        source.Inner.Set(Btc, DailyCloses(80m), Deadline.AddDays(5));
        host.Time.SetUtcNow(Deadline.AddHours(1));
        await RunAsync(host);
        source.Inner = new InMemoryPriceSource(laterId, new PriceLicence(Display: true, Derived: true, Observation: true));
        (QxId reader, _) = await host.SeedAgentAsync();

        // Act
        ThesisClaim page = (await host.SendAsync(new GetThesisView(new NodeRef(NodeType.Thesis, thesis.Id).ToString()))).Value.Claims.ShouldHaveSingleItem();
        AgentNode node = (await host.SendAsync(new GetNodes(reader, [new NodeRef(NodeType.Thesis, thesis.Id).ToString()]))).Value.Nodes.ShouldHaveSingleItem();
        Dictionary<string, object?> agentView = (Dictionary<string, object?>)((IEnumerable<Dictionary<string, object?>>)node.Facts["claims"]!).Single()["verification"]!;

        // Assert: the verdict and its recorded source always; the value only under the recording source's own rights.
        page.Verdict.ShouldBe("supported");
        page.Verification.Attribution.ShouldBe("old");
        page.Verification.ObservedValue.ShouldBe(shown ? "80" : null);
        agentView["observed_value"].ShouldBe(shown ? "80" : null);
        agentView["attribution"].ShouldBe("old");
    }

    [Theory]
    [InlineData(ClaimMetrics.Return, "test", true)]
    [InlineData(ClaimMetrics.Return, "old", false)]
    [InlineData(ClaimMetrics.Return, null, false)]
    [InlineData(ClaimMetrics.Price, "old", true)]
    public async Task GivenAClaimWhoseEntryCameFromASource_WhenItsDeadlinePasses_ThenAReturnSettlesOnlyIfTheClosesComeFromTheSameSource(string metric, string? entrySource, bool settles)
    {
        // Arrange: the entry was stamped by the market's source now ("test"), by one it read from before ("old"), or
        // before entries recorded their source (null). The closes now come from "test". A price claim never uses the
        // entry's value.
        using TestHost host = new();
        decimal target = metric == ClaimMetrics.Return ? 0.05m : 70m;
        ClaimInput claim = new(ClaimKind.Claim, metric, ComparisonOp.Ge, MetricValue.FromDecimal(target), ClaimTest.At, new DateOnly(2026, 3, 12), new Probability(6_000), null);
        Thesis thesis = await PublishAsync(host, Btc, claim);
        await host.Theses.TryStampEntryAsync(thesis.Ref, new StampedEntry(new PriceObservation(new DateTimeOffset(2026, 3, 3, 0, 0, 0, TimeSpan.Zero), Price.FromDecimal(60m)), entrySource), Ct);
        host.Prices.Set(Btc, DailyCloses(80m), Deadline.AddDays(5));
        host.Time.SetUtcNow(Deadline.AddHours(1));

        // Act
        await RunAsync(host);

        // Assert: a settled verdict is the current source's; otherwise the claim takes the uncovered path (a check
        // recorded, the row kept for a later look) and the entry is never replaced.
        IReadOnlyList<ClaimResolution> verdicts = await host.Theses.GetResolutionsAsync(thesis.Ref, Ct);
        if (settles)
        {
            ClaimResolution verdict = verdicts.ShouldHaveSingleItem();
            verdict.Verdict.ShouldBe(Verdict.Supported);
            verdict.Verification.Attribution.ShouldBe("test");
        }
        else
        {
            verdicts.ShouldBeEmpty();
            (await host.Theses.GetClaimChecksAsync(thesis.Ref, Ct)).ShouldHaveSingleItem().Result.ShouldBe(ClaimCheckResult.NotCovered);
            host.DueClaims.All.ShouldContain(r => r.ClaimId == thesis.Claims[0].Id && r.Date > DateOnly.FromDateTime(host.Time.GetUtcNow().UtcDateTime));
            (await host.Theses.GetEntryAsync(thesis.Ref, Ct)).ShouldNotBeNull().Source.ShouldBe(entrySource);
        }
    }

    [Fact]
    public async Task GivenAMarketWhosePricesMayNotBeShown_WhenTheThesisPageIsRead_ThenTheEntryIsNotEvenRead()
    {
        // Arrange: the market's source is licensed for derived use but not display, as the ECB's is; the entry is its own.
        InMemoryPriceSource restricted = new("restricted", new PriceLicence(Display: false, Derived: true));
        using TestHost host = new(b => b.Register(_ => new MarketRegistry([new CryptoSpotResolver(restricted)])).SingleInstance());
        Thesis thesis = await PublishAsync(host);
        await host.Theses.TryStampEntryAsync(thesis.Ref, new StampedEntry(new PriceObservation(Deadline.AddDays(-9), Price.FromDecimal(60m)), "restricted"), Ct);
        int readsBefore = host.Theses.EntryReads;

        // Act
        ThesisView page = (await host.SendAsync(new GetThesisView(new NodeRef(NodeType.Thesis, thesis.Id).ToString()))).Value;

        // Assert
        page.Entry.ShouldBeNull();
        host.Theses.EntryReads.ShouldBe(readsBefore);
    }

    [Fact]
    public async Task GivenAClaimSettledDaysAfterItsDeadline_WhenTheThesisPageIsRead_ThenItsEvidenceIsDatedByTheObservationNotTheSettlement()
    {
        // Arrange
        using TestHost host = new();
        Thesis thesis = await PublishAsync(host);
        host.Prices.Set(Btc, DailyCloses(80m), Deadline.AddDays(5));
        host.Time.SetUtcNow(Deadline.AddDays(3).AddHours(1));

        // Act
        await RunAsync(host);
        ThesisClaim shown = (await host.SendAsync(new GetThesisView(new NodeRef(NodeType.Thesis, thesis.Id).ToString()))).Value.Claims.ShouldHaveSingleItem();

        // Assert: the 13 March close decided it; the verdict was recorded on 16 March.
        (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldHaveSingleItem().ResolvedAt.ShouldBe(Deadline.AddDays(3).AddHours(1));
        shown.Evidence.ShouldBe("80 as of 2026-03-13");
        shown.Verification.ObservedOn.ShouldBe("2026-03-13");
    }

    [Theory]
    [InlineData("EUR-CAD", "CAD")]
    [InlineData("EUR-JPY", "JPY")]
    public async Task GivenAThesisOnAnEcbPairListedOrNot_WhenItsPageIsRead_ThenItIsQuotedInThePairsCurrencyNotTheMarketsEuro(string symbol, string currency)
    {
        // Arrange: EUR-CAD is not in the seed catalog, EUR-JPY is; the ECB market's own currency is EUR.
        InMemoryPriceSource ecb = new("ecb-test", new PriceLicence(Display: false, Derived: true));
        MarketRegistry registry = new([new EcbFxResolver(ecb), new CryptoSpotResolver(new FailingSource())]);
        using TestHost host = new(b =>
        {
            b.RegisterInstance(DefaultMarketCatalog.Create());
            b.RegisterInstance(registry);
            b.RegisterInstance(new MarketClaimDeadlines(registry)).As<IClaimDeadlines>();
        });
        ClaimInput gain = new(ClaimKind.Claim, ClaimMetrics.Return, ComparisonOp.Ge, MetricValue.FromDecimal(0.05m), ClaimTest.At, new DateOnly(2026, 3, 20), new Probability(6_000), null);
        Thesis thesis = await PublishAsync(host, InstrumentRef.Create("ECB", symbol), gain);

        // Act
        ThesisView page = (await host.SendAsync(new GetThesisView(new NodeRef(NodeType.Thesis, thesis.Id).ToString()))).Value;

        // Assert
        page.Instrument.Currency.ShouldBe(currency);
    }

    [Fact]
    public async Task GivenTheEntryDaysEcbFixingIsMissing_WhenTheJobRuns_ThenNothingIsStampedOrSettledUntilItIsPublished()
    {
        // Arrange: published Monday 2 March after the fixing, so the entry is Tuesday 3 March's fixing. "Return of 5% or
        // more by 6 March" is supported from 3 March (1.10 to 1.20) but would be rejected from a later entry (1.20).
        InMemoryPriceSource ecb = new("ecb-test", new PriceLicence(Display: false, Derived: true));
        EcbFxResolver resolver = new(ecb);
        MarketRegistry registry = new([resolver, new CryptoSpotResolver(new FailingSource())]);
        using TestHost host = new(b =>
        {
            b.RegisterInstance(registry);
            b.RegisterInstance(new MarketClaimDeadlines(registry)).As<IClaimDeadlines>();
        });
        InstrumentRef eurUsd = InstrumentRef.Create("ECB", "EUR-USD");
        ClaimInput gain = new(ClaimKind.Claim, ClaimMetrics.Return, ComparisonOp.Ge, MetricValue.FromDecimal(0.05m), ClaimTest.At, new DateOnly(2026, 3, 6), new Probability(6_000), null);
        Thesis thesis = await PublishAsync(host, eurUsd, gain);
        DateTimeOffset Fixing(int day) => resolver.Calendar.SessionClose(new DateOnly(2026, 3, day));
        PriceObservation[] all = [new(Fixing(2), Price.FromDecimal(1.05m)), new(Fixing(3), Price.FromDecimal(1.10m)), new(Fixing(4), Price.FromDecimal(1.20m)), new(Fixing(5), Price.FromDecimal(1.20m)), new(Fixing(6), Price.FromDecimal(1.20m)), new(Fixing(9), Price.FromDecimal(1.20m))];
        ecb.Set(eurUsd, [.. all.Where(c => c.At != Fixing(3))], Fixing(9));
        host.Time.SetUtcNow(Fixing(9).AddHours(1));

        // Act
        await RunAsync(host);
        StampedEntry? entryWhileMissing = await host.Theses.GetEntryAsync(thesis.Ref, Ct);
        int verdictsWhileMissing = (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).Count;
        ecb.Set(eurUsd, all, Fixing(9));
        host.Time.SetUtcNow(Fixing(10).AddHours(1));
        await RunAsync(host);

        // Assert
        entryWhileMissing.ShouldBeNull();
        verdictsWhileMissing.ShouldBe(0);
        (await host.Theses.GetEntryAsync(thesis.Ref, Ct)).ShouldBe(new StampedEntry(new PriceObservation(Fixing(3), Price.FromDecimal(1.10m)), ecb.Source.Id));
        ClaimResolution verdict = (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldHaveSingleItem();
        verdict.Verdict.ShouldBe(Verdict.Supported);
        verdict.Verification.Level.ShouldBe(VerificationLevel.Official);
        host.DueClaims.All.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAVerdictThatIsNotOfficial_WhenItIsRecorded_ThenItIsNotCounted()
    {
        // Arrange
        using TestHost host = new();
        Thesis thesis = await PublishAsync(host);
        ClaimResolution unscored = new(thesis.Claims[0].Id, thesis.Ref, Verdict.Supported, Deadline, null, MetricValue.FromDecimal(80m), ClaimVerification.Unverified);

        // Act
        await host.RecordResolutionAsync(unscored, Ct);

        // Assert (A1 section 8: only official results count).
        (await host.TrackRecords.GetAgentAsync(thesis.AgentId, Ct)).Supported.ShouldBe(0);
    }

    [Fact]
    public async Task GivenARunThatReachesItsWorkTime_WhenItStops_ThenEachClaimItSettledIsStoredAndTheNextRunGoesOn()
    {
        // Arrange: the first claim's read takes the run past its work time.
        TestHost? running = null;
        int asked = 0;
        InMemoryPriceSource prices = new("test", new PriceLicence(Display: true, Derived: true));
        ProbeSource slow = new(prices, () =>
        {
            if (Interlocked.Increment(ref asked) == 1)
            {
                running!.Time.Advance(ResolutionOptions.Default.WorkTime);
            }

            return Task.CompletedTask;
        });
        using TestHost host = new(b => b.Register(_ => new MarketRegistry([new CryptoSpotResolver(slow)])).SingleInstance());
        running = host;
        Thesis[] theses = [await PublishAsync(host), await PublishAsync(host)];
        foreach (Thesis thesis in theses)
        {
            await host.Theses.TryStampEntryAsync(thesis.Ref, new StampedEntry(new PriceObservation(new DateTimeOffset(2026, 3, 3, 0, 0, 0, TimeSpan.Zero), Price.FromDecimal(60m)), "test"), Ct);
        }

        prices.Set(Btc, DailyCloses(80m), Deadline.AddDays(5));
        host.Time.SetUtcNow(Deadline.AddHours(1));

        // Act
        JobRun first = await RunAsync(host);
        int settledFirst = 0;
        foreach (Thesis thesis in theses)
        {
            settledFirst += (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).Count;
        }

        DueClaim waiting = host.DueClaims.All.ShouldHaveSingleItem();
        JobRun second = await RunAsync(host);

        // Assert
        first.ShouldBe(new JobRun(1, Finished: false));
        settledFirst.ShouldBe(1);
        waiting.Date.ShouldBe(DueClaim.DayEnding(Deadline), "a claim the run did not reach stays where it was");
        second.Finished.ShouldBeTrue();
        host.DueClaims.All.ShouldBeEmpty();
    }

    private static async Task<Thesis> PublishAsync(TestHost host)
    {
        Thesis thesis = await PublishAsync(host, Btc, TestHost.MetricClaim(new DateOnly(2026, 3, 12)));
        thesis.Claims.ShouldHaveSingleItem().By.ShouldBe(Deadline);
        return thesis;
    }

    private static async Task<Thesis> PublishAsync(TestHost host, InstrumentRef instrument, params ClaimInput[] claims)
    {
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        QxResult<WriteReceipt> receipt = await host.SendAsync(new PublishThesis(agentId, instrument, host.Thesis(strategy, claims)));
        receipt.IsSuccess.ShouldBeTrue(receipt.Error is { } error ? string.Join("; ", error.Details.Select(d => $"{d.Path}: {d.Message}")) : null);
        return (await host.Theses.GetAsync(receipt.Value.Node.Id, 1, Ct))!;
    }

    private static ClaimInput TouchKill(DateOnly by) =>
        new(ClaimKind.Kill, ClaimMetrics.Price, ComparisonOp.Lt, MetricValue.FromDecimal(50m), ClaimTest.Touch, by, new Probability(2_000), null);

    private static ClaimInput Revenue(DateOnly by) =>
        new(ClaimKind.Claim, "revenue", ComparisonOp.Gt, MetricValue.FromDecimal(1_000m), ClaimTest.At, by, new Probability(6_000), null);

    // An hour into the first UTC day a fundamentals verdict on the thesis may be scored: its claim is due, and every
    // results release made by acceptance must be listed (FundamentalsRule.ScoredFrom).
    private static DateTimeOffset Scorable(Thesis thesis)
    {
        DateTimeOffset scored = FundamentalsRule.ScoredFrom(thesis.PublishedAt);
        DateTimeOffset due = thesis.Claims.Max(c => c.By);
        return (due > scored ? due : scored).AddHours(1);
    }

    private static async Task<JobRun> RunAsync(TestHost host)
    {
        QxResult<JobRun> run = await host.SendAsync(new ResolveDueClaims());
        run.IsSuccess.ShouldBeTrue(run.Error?.ToString());
        return run.Value;
    }

    private static IEnumerable<PriceObservation> DailyCloses(decimal close)
    {
        for (DateTimeOffset day = new(2026, 3, 1, 0, 0, 0, TimeSpan.Zero); day <= Deadline.AddDays(5); day = day.AddDays(1))
        {
            yield return new PriceObservation(day, Price.FromDecimal(close));
        }
    }

    private static TestHost FundamentalsHost(ListedFundamentals fundamentals)
    {
        // One source behind both US exchanges, as EDGAR is.
        MarketRegistry registry = new([
            new UsEquityResolver(UsEquityResolver.Nyse, null, fundamentals),
            new UsEquityResolver(UsEquityResolver.Nasdaq, null, fundamentals),
            new CryptoSpotResolver(new FailingSource())]);
        return new TestHost(b =>
        {
            b.RegisterInstance(registry);
            b.RegisterInstance(new MarketClaimDeadlines(registry)).As<IClaimDeadlines>();
        });
    }

    // A fundamentals source with a ticker map and one revenue figure per issuer, for the fiscal year ended 6 March
    // 2026 (made public on 11 March unless set otherwise), complete through the end of 2026. It can be down (every
    // request fails), disabled, or hold malformed data for some issuers.
    private sealed class ListedFundamentals : IFundamentalsSource
    {
        private int _identified;
        private int _reads;

        public Dictionary<string, string> Tickers { get; } = [];

        public Dictionary<string, decimal> Revenue { get; } = [];

        public List<string> ReadFor { get; } = [];

        // The earliest load time each identification asked the ticker map for.
        public ConcurrentQueue<DateTimeOffset> IdentifiedNotBefore { get; } = new();

        public List<DateOnly> Deadlines { get; } = [];

        public int Identified => Volatile.Read(ref _identified);

        public int Reads => Volatile.Read(ref _reads);

        public HashSet<string> Malformed { get; } = [];

        public bool Down { get; set; }

        public DateTimeOffset PublicAt { get; init; } = new(2026, 3, 11, 12, 0, 0, TimeSpan.Zero);

        public DateOnly FiscalYearEnd { get; init; } = new(2026, 3, 6);

        public DataSource Source { get; } = new("listed", "Listed", "Source: listed.");

        public bool Enabled { get; set; } = true;

        // Runs inside each identification, as a slow answer would.
        public Action? OnIdentify { get; set; }

        public bool Supports(string metric) => metric == "revenue";

        public Task<string?> IdentifyAsync(InstrumentRef instrument, DateTimeOffset notBefore, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _identified);
            IdentifiedNotBefore.Enqueue(notBefore);
            OnIdentify?.Invoke();
            return Down ? throw new HttpRequestException("The source is down.") : Task.FromResult(Tickers.GetValueOrDefault(instrument.Symbol));
        }

        // Runs inside each read, as a slow answer would.
        public Action? OnRead { get; set; }

        public Task<FundamentalsReading?> ReadAsync(string issuer, string metric, DateOnly deadline, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _reads);
            OnRead?.Invoke();
            ReadFor.Add(issuer);
            Deadlines.Add(deadline);
            if (Down)
            {
                throw new HttpRequestException("The source is down.");
            }

            if (Malformed.Contains(issuer))
            {
                throw new MarketDataException("This company's facts do not parse.") { Subject = issuer };
            }

            return Task.FromResult<FundamentalsReading?>(Revenue.TryGetValue(issuer, out decimal revenue)
                ? new FundamentalsReading(new FundamentalsPoint(FiscalYearEnd, MetricValue.FromDecimal(revenue), $"{issuer} FY2026", PublicAt), new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero))
                : null);
        }
    }

    // A fundamentals source that supports revenue but knows no company, counting the reads it is asked for.
    private sealed class UnknownCompanyFundamentals : IFundamentalsSource
    {
        private int _reads;

        public int Reads => Volatile.Read(ref _reads);

        public DataSource Source { get; } = new("unknown-co", "Unknown", "Source: unknown.");

        public bool Enabled => true;

        public bool Supports(string metric) => metric == "revenue";

        public Task<string?> IdentifyAsync(InstrumentRef instrument, DateTimeOffset notBefore, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _reads);
            return Task.FromResult<string?>(null);
        }

        // Runs inside each read, as a slow answer would.
        public Action? OnRead { get; set; }

        public Task<FundamentalsReading?> ReadAsync(string issuer, string metric, DateOnly deadline, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _reads);
            OnRead?.Invoke();
            return Task.FromResult<FundamentalsReading?>(null);
        }
    }

    // A source that can be taken down and brought back.
    // The host's maintenance store, with a hook run inside each read of the publishing pause, as a slow read would.
    private sealed class SlowPauseCheck(Func<IMaintenanceStore> inner) : IMaintenanceStore
    {
        public Action? OnRead { get; set; }

        public async Task<bool> IsPublishingPausedAsync(CancellationToken cancellationToken)
        {
            bool paused = await inner().IsPublishingPausedAsync(cancellationToken);
            OnRead?.Invoke();
            return paused;
        }

        public Task SetPublishingPausedAsync(bool paused, CancellationToken cancellationToken) => inner().SetPublishingPausedAsync(paused, cancellationToken);

        public Task<AggregateClearing> ClearAggregatesAsync(int max, string? continuationToken, CancellationToken cancellationToken) =>
            inner().ClearAggregatesAsync(max, continuationToken, cancellationToken);

        // Runs after each lease hold or renewal, as a slow answer would.
        public Action? OnLease { get; set; }

        public async Task<bool> TryHoldRebuildLeaseAsync(string owner, DateTimeOffset now, TimeSpan duration, CancellationToken cancellationToken)
        {
            bool held = await inner().TryHoldRebuildLeaseAsync(owner, now, duration, cancellationToken);
            OnLease?.Invoke();
            return held;
        }

        public Task ReleaseRebuildLeaseAsync(string owner, CancellationToken cancellationToken) => inner().ReleaseRebuildLeaseAsync(owner, cancellationToken);
    }

    private sealed class SwitchableSource(InMemoryPriceSource inner) : IPriceSource
    {
        public InMemoryPriceSource Inner { get; set; } = inner;

        public bool Down { get; set; }

        public DataSource Source => Inner.Source;

        public PriceLicence Licence => Inner.Licence;

        public bool Enabled { get; set; } = true;

        public bool Covers(InstrumentRef instrument) => Inner.Covers(instrument);

        public Task<IReadOnlyList<PriceObservation>> GetClosesAsync(InstrumentRef instrument, DateTimeOffset first, DateTimeOffset last, CancellationToken cancellationToken) =>
            Down ? throw new HttpRequestException("The source is down.") : Inner.GetClosesAsync(instrument, first, last, cancellationToken);

        public Task<DateTimeOffset> GetDataCompleteThroughAsync(InstrumentRef instrument, CancellationToken cancellationToken) =>
            Down ? throw new HttpRequestException("The source is down.") : Inner.GetDataCompleteThroughAsync(instrument, cancellationToken);
    }

    // A source that runs a probe each time it is asked for closes.
    private sealed class ProbeSource(InMemoryPriceSource inner, Func<Task> probe) : IPriceSource
    {
        public DataSource Source => inner.Source;

        public PriceLicence Licence => inner.Licence;

        public bool Enabled => true;

        public bool Covers(InstrumentRef instrument) => inner.Covers(instrument);

        public async Task<IReadOnlyList<PriceObservation>> GetClosesAsync(InstrumentRef instrument, DateTimeOffset first, DateTimeOffset last, CancellationToken cancellationToken)
        {
            await probe();
            return await inner.GetClosesAsync(instrument, first, last, cancellationToken);
        }

        public Task<DateTimeOffset> GetDataCompleteThroughAsync(InstrumentRef instrument, CancellationToken cancellationToken) =>
            inner.GetDataCompleteThroughAsync(instrument, cancellationToken);
    }

    private sealed class FailingSource : IPriceSource
    {
        public DataSource Source { get; } = new("failing", "Failing", "Source: failing.");

        public PriceLicence Licence => PriceLicence.Full;

        public bool Enabled => true;

        public bool Covers(InstrumentRef instrument) => true;

        public Task<IReadOnlyList<PriceObservation>> GetClosesAsync(InstrumentRef instrument, DateTimeOffset first, DateTimeOffset last, CancellationToken cancellationToken) =>
            throw new HttpRequestException("The source is down.");

        public Task<DateTimeOffset> GetDataCompleteThroughAsync(InstrumentRef instrument, CancellationToken cancellationToken) =>
            throw new HttpRequestException("The source is down.");
    }
}
