// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Quorix.Application.Configuration;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Features.Views;
using Quorix.Application.Results;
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
        (await host.Theses.GetEntryAsync(thesis.Ref, Ct)).ShouldNotBeNull().At.ShouldBe(new DateTimeOffset(2026, 3, 3, 0, 0, 0, TimeSpan.Zero));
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
        await host.DueClaims.AddAsync(new DueClaim("CRYPTO", new DateOnly(2026, 3, 13), thesis.Claims[0].Id, thesis.Ref), Ct);
        await RunAsync(host);

        // Assert
        (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldHaveSingleItem();
        (await host.TrackRecords.GetAgentAsync(thesis.AgentId, Ct)).Supported.ShouldBe(1, "a verdict is counted once");
        host.DueClaims.All.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenDataNotYetInForTheDeadline_WhenTheJobRuns_ThenTheClaimMovesToTomorrowUntilTheLateCheckWindowCloses()
    {
        // Arrange
        using TestHost host = new(b => b.RegisterInstance(new ResolutionOptions { LateCheckDays = 2 }));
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

        // Assert
        moved.Date.ShouldBe(new DateOnly(2026, 3, 14));
        movedAgain.Date.ShouldBe(new DateOnly(2026, 3, 15));
        host.DueClaims.All.ShouldBeEmpty("two days after the deadline the late-check window has closed");
        (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenNoEnabledSourceCoversTheClaim_WhenTheJobRuns_ThenItStaysUnverifiedAwaitingVerificationUntilTheWindowCloses()
    {
        // Arrange
        InMemoryPriceSource disabled = new("test", PriceLicence.Full, enabled: false);
        disabled.Set(Btc, DailyCloses(80m), Deadline.AddDays(5));
        using TestHost host = new(b =>
        {
            b.Register(_ => new MarketRegistry([new CryptoSpotResolver(disabled)])).SingleInstance();
            b.RegisterInstance(new ResolutionOptions { WindowDays = 1 });
        });
        Thesis thesis = await PublishAsync(host);
        host.Time.SetUtcNow(Deadline.AddHours(1));

        // Act
        await RunAsync(host);
        DueClaim kept = host.DueClaims.All.ShouldHaveSingleItem();
        ThesisClaim shown = (await host.SendAsync(new GetThesisView(new NodeRef(NodeType.Thesis, thesis.Id).ToString()))).Value.Claims.ShouldHaveSingleItem();
        host.Time.SetUtcNow(Deadline.AddDays(1).AddHours(1));
        await RunAsync(host);

        // Assert
        kept.Date.ShouldBe(new DateOnly(2026, 3, 14));
        shown.Verification.ShouldBe(new ClaimVerificationView("unverified", "none", "verified", "Unverified", Awaiting: true, null, null, null, null));
        host.DueClaims.All.ShouldBeEmpty("the verification window has closed");
        (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldBeEmpty("nothing is faked when no source covers the claim");
        (await host.Theses.GetEntryAsync(thesis.Ref, Ct)).ShouldBeNull("no entry is stamped from a disabled source");
    }

    [Fact]
    public async Task GivenAFailingSource_WhenTheJobRuns_ThenTheRunFinishesAndTheClaimWaitsWhereItIs()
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
        host.DueClaims.All.ShouldHaveSingleItem().ShouldBe(row);
        (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenARowNamingAThesisThatIsNotStored_WhenTheJobRuns_ThenItIsLeftAndOtherClaimsStillSettle()
    {
        // Arrange
        using TestHost host = new();
        Thesis thesis = await PublishAsync(host);
        host.Prices.Set(Btc, DailyCloses(80m), Deadline.AddDays(5));
        DueClaim orphan = new("CRYPTO", new DateOnly(2026, 3, 13), TestHost.NewId(), new VersionRef(TestHost.NewId(), 1));
        await host.DueClaims.AddAsync(orphan, Ct);
        host.Time.SetUtcNow(Deadline.AddHours(1));

        // Act
        await RunAsync(host);

        // Assert
        host.DueClaims.All.ShouldHaveSingleItem().ShouldBe(orphan);
        (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldHaveSingleItem();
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
        host.DueClaims.All.ShouldHaveSingleItem().Date.ShouldBe(new DateOnly(2026, 3, 13));
        (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldBeEmpty();
        ThesisClaim shown = (await host.SendAsync(new GetThesisView(new NodeRef(NodeType.Thesis, thesis.Id).ToString()))).Value.Claims.ShouldHaveSingleItem();
        shown.Verification.Expected.ShouldBe("official");
        shown.Verification.Awaiting.ShouldBeFalse();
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

    private static async Task<Thesis> PublishAsync(TestHost host)
    {
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        QxResult<WriteReceipt> receipt = await host.SendAsync(new PublishThesis(agentId, Btc, host.Thesis(strategy, TestHost.MetricClaim(new DateOnly(2026, 3, 12)))));
        receipt.IsSuccess.ShouldBeTrue(receipt.Error?.ToString());
        Thesis thesis = (await host.Theses.GetAsync(receipt.Value.Node.Id, 1, Ct))!;
        thesis.Claims.ShouldHaveSingleItem().By.ShouldBe(Deadline);
        return thesis;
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
