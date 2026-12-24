// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Text.Json;
using Autofac;
using Quorix.Application.Configuration;
using Quorix.Application.Content;
using Quorix.Application.Enforcement;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Features.Views;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Views;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Units;

namespace Quorix.Application.Tests.Features.Views;

/// <summary>The claims timeline of the instrument page (<see cref="InstrumentView.Claims"/>).</summary>
public sealed class ClaimsTimelineTests
{
    private const string Wording = "The author's own wording";

    private static readonly MarketCatalog Catalog = new()
    {
        Markets = [new Market("NYSE", "New York Stock Exchange", ResolutionMode.DailyClose, "USD", "America/New_York", "test", null, 0)],
        Instruments = [new Instrument(TestHost.Ko, AssetClass.Equity, "USD", 1) { Name = "Coca-Cola" }],
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAThesisWithClaimsASignpostAndAKillCriterion_WhenTheInstrumentPageIsRead_ThenEachJudgedClaimReadsAsOnTheThesisPageWithoutTheAuthorsWording()
    {
        // Arrange
        using TestHost host = CatalogHost();
        ClaimInput claim = TestHost.MetricClaim(host.Today.AddDays(10), Wording);
        Thesis thesis = await PublishAsync(
            host,
            claim,
            claim with { Kind = ClaimKind.Kill, Op = ComparisonOp.Lt },
            claim with { Kind = ClaimKind.Signpost, By = host.Today.AddDays(11) },
            new ClaimInput(ClaimKind.Claim, ClaimMetrics.Text, null, null, ClaimTest.At, host.Today.AddDays(12), new Probability(3_000), Wording));

        // Act
        InstrumentView page = await ReadAsync(host);
        ThesisView own = (await host.SendAsync(new GetThesisView(new NodeRef(NodeType.Thesis, thesis.Id).ToString()))).Value;

        // Assert
        page.Claims.AsOf.ShouldBe(ThesisFacts.Date(host.Time.GetUtcNow()));
        page.Claims.Truncated.ShouldBeFalse();
        page.Claims.Items.Select(c => c.Key).ShouldBe(["c1", "s1", "c2"]);
        page.Claims.Items.Select(c => (c.Key, c.Text, c.Deadline, c.ProbabilityBps, c.Verdict)).ShouldBe(own.Claims.Select(c => (c.Key, c.Text, c.Deadline, c.ProbabilityBps, c.Verdict)));
        page.Claims.Items.ShouldAllBe(c => c.ThesisId == own.Id && c.Agent == own.Agent && c.Speculative == own.Speculative && c.Direction == "bull" && c.PublishedOn == own.PublishedOn && c.HasPage);
        own.Claims.ShouldAllBe(c => c.AuthorText == Wording);
        JsonSerializer.Serialize(page.Claims).ShouldNotContain("wording", Case.Insensitive);
    }

    [Fact]
    public async Task GivenOpenOverdueAndDecidedClaims_WhenTheInstrumentPageIsRead_ThenTheNextDeadlinesComeFirstAndThenTheLatestOfTheOthers()
    {
        // Arrange: by day of the deadline, from a thesis for each side and one without a direction.
        using TestHost host = CatalogHost();
        Thesis template = await PublishAsync(host);
        DateTimeOffset now = host.Time.GetUtcNow();
        await CopyAsync(host, template, ThesisAction.Sell, now.AddDays(3), now.AddDays(-2));
        await CopyAsync(host, template, ThesisAction.Hold, now.AddDays(1), now.AddDays(-9));
        Thesis decided = await CopyAsync(host, template, ThesisAction.Buy, now.AddDays(2), now.AddDays(-5));
        await DecideAsync(host, decided, decided.Claims[0], Verdict.Supported, ClaimVerification.ByTrustedVerifiers(now));

        // Act
        IReadOnlyList<TimelineClaim> items = (await ReadAsync(host)).Claims.Items;

        // Assert: the template's own claim is due after ten days; the one decided before its deadline is no longer open.
        items.Select(c => (DateOnly.ParseExact(c.Deadline, "yyyy-MM-dd").DayNumber - host.Today.DayNumber, c.Direction, c.Verdict)).ShouldBe(
        [
            (1, null, "pending"), (3, "bear", "pending"), (10, "bull", "pending"),
            (2, "bull", "supported"), (-2, "bear", "pending"), (-5, "bull", "pending"), (-9, null, "pending"),
        ]);
    }

    [Fact]
    public async Task GivenClaimsDueOnOneDayAtDifferentHours_WhenTheInstrumentPageIsRead_ThenTheyKeepTheAuthorsOrder()
    {
        // Arrange: midnight is the end of the day before, which is also the day of the session close.
        using TestHost host = CatalogHost();
        DateTimeOffset midnight = new(host.Today.AddDays(5).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        Thesis copy = await CopyAsync(host, await PublishAsync(host), ThesisAction.Buy, midnight, midnight.AddHours(-4));

        // Act
        string id = new NodeRef(NodeType.Thesis, copy.Id).ToString();
        TimelineClaim[] items = [.. (await ReadAsync(host)).Claims.Items.Where(c => c.ThesisId == id)];

        // Assert
        items.Select(c => c.Key).ShouldBe(["c1", "c2"]);
        items[0].Deadline.ShouldBe(items[1].Deadline);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public async Task GivenMoreClaimsThanTheTimelineHolds_WhenTheInstrumentPageIsRead_ThenTheOneDueLongestAgoIsLeftOutAndTheListSaysSo(int extra, bool truncated)
    {
        // Arrange: the template's claim, 50 more open ones, and overdue ones up to the limit and past it.
        using TestHost host = CatalogHost();
        Thesis template = await PublishAsync(host);
        DateTimeOffset now = host.Time.GetUtcNow();
        int overdue = GetInstrumentViewHandler.MaxTimelineClaims - 51 + extra;
        foreach (int day in Enumerable.Range(1, 50).Concat(Enumerable.Range(1, overdue).Select(d => -d)))
        {
            await CopyAsync(host, template, ThesisAction.Buy, now.AddDays(day));
        }

        // Act
        ClaimsTimeline timeline = (await ReadAsync(host)).Claims;

        // Assert
        timeline.Items.Count.ShouldBe(GetInstrumentViewHandler.MaxTimelineClaims);
        timeline.Truncated.ShouldBe(truncated);
        timeline.Items[^1].Deadline.ShouldBe(ThesisFacts.Date(now.AddDays(extra - overdue)));
    }

    [Fact]
    public async Task GivenMoreThesesThanAPageReads_WhenTheInstrumentPageIsRead_ThenTheTimelineSaysItIsCutThoughItIsShort()
    {
        // Arrange: older theses of a banned agent fill the read, so few claims are shown.
        using TestHost host = CatalogHost();
        Thesis hidden = await PublishAsync(host);
        for (int i = 1; i < PublicTheses.MaxListed; i++)
        {
            await CopyAsync(host, hidden, ThesisAction.Buy, hidden.Claims[0].By);
        }

        NodeRef agent = new(NodeType.Agent, hidden.AgentId);
        await host.ApplySanctionAsync(new SanctionDecision(agent, SanctionStep.AgentBan, "fund_extraction", [agent], DecisionMaker.Human, [TestHost.NewId()], null));
        await PublishAsync(host);

        // Act
        ClaimsTimeline timeline = (await ReadAsync(host)).Claims;

        // Assert
        timeline.Items.ShouldHaveSingleItem();
        timeline.Truncated.ShouldBeTrue();
    }

    [Theory]
    [InlineData(VerificationLevel.Official, "official")]
    [InlineData(VerificationLevel.Verified, "verified")]
    [InlineData(VerificationLevel.Unverified, null)]
    public async Task GivenADecidedClaim_WhenTheInstrumentPageIsRead_ThenItCarriesTheRecordedVerdictAndOnlyAnOfficialOrVerifiedLevel(VerificationLevel recorded, string? level)
    {
        // Arrange
        using TestHost host = CatalogHost();
        Thesis thesis = await PublishAsync(host);
        DateTimeOffset now = host.Time.GetUtcNow();
        await DecideAsync(host, thesis, thesis.Claims[0], Verdict.Rejected, recorded switch
        {
            VerificationLevel.Official => ClaimVerification.ByResolver("test-source", "test reference", now),
            VerificationLevel.Verified => ClaimVerification.ByTrustedVerifiers(now),
            _ => ClaimVerification.Unverified,
        });

        // Act
        TimelineClaim claim = (await ReadAsync(host)).Claims.Items.ShouldHaveSingleItem();

        // Assert
        claim.Verdict.ShouldBe("rejected");
        claim.Level.ShouldBe(level);
    }

    [Fact]
    public async Task GivenAQuarantinedThesis_WhenTheInstrumentPageIsRead_ThenItsClaimsStayAsItsCardDoesWithoutTheAuthorsWording()
    {
        // Arrange
        using TestHost host = CatalogHost();
        Thesis thesis = await PublishAsync(host, new ClaimInput(ClaimKind.Claim, ClaimMetrics.Text, null, null, ClaimTest.At, host.Today.AddDays(12), new Probability(3_000), Wording));
        NodeRef node = new(NodeType.Thesis, thesis.Id);
        await host.ApplySanctionAsync(new SanctionDecision(node, SanctionStep.ContentQuarantine, "spam", [node], DecisionMaker.Automated, [], TimeSpan.FromDays(7)));

        // Act
        InstrumentView page = await ReadAsync(host);

        // Assert
        page.BullTheses.ShouldHaveSingleItem().Agent.Moderation.ShouldBe("quarantined");
        TimelineClaim claim = page.Claims.Items.ShouldHaveSingleItem();
        claim.Agent.Moderation.ShouldBe("quarantined");
        claim.Text.ShouldStartWith("Judged by a jury by ");
        JsonSerializer.Serialize(page).ShouldNotContain("wording", Case.Insensitive);
    }

    private static TestHost CatalogHost() => new(b => b.RegisterInstance(Catalog));

    private static async Task<InstrumentView> ReadAsync(TestHost host)
    {
        QxResult<InstrumentView> result = await host.SendAsync(new GetInstrumentView("KO"));
        result.IsSuccess.ShouldBeTrue(result.Error?.ToString());
        return result.Value;
    }

    private static async Task<Thesis> PublishAsync(TestHost host, params ClaimInput[] claims)
    {
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        QxResult<Quorix.Application.Writes.WriteReceipt> receipt = await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy, claims)));
        receipt.IsSuccess.ShouldBeTrue(receipt.Error?.ToString());
        return (await host.Theses.GetAsync(receipt.Value.Node.Id, 1, Ct))!;
    }

    // Stored directly, because the publish path refuses a deadline in the past.
    private static async Task<Thesis> CopyAsync(TestHost host, Thesis template, ThesisAction action, params DateTimeOffset[] deadlines)
    {
        ImmutableArray<Claim> claims = [.. deadlines.Select(by => template.Claims[0] with { Id = TestHost.NewId(), By = by })];
        Thesis copy = template with { Id = TestHost.NewId(), Action = action, Claims = claims };
        await host.Theses.PublishAsync(copy, ContentHash.Of("{}"u8), Ct);
        return copy;
    }

    private static async Task DecideAsync(TestHost host, Thesis thesis, Claim claim, Verdict verdict, ClaimVerification verification) =>
        (await host.RecordResolutionAsync(new ClaimResolution(claim.Id, thesis.Ref, verdict, host.Time.GetUtcNow(), null, null, verification), Ct)).ShouldBeTrue();
}
