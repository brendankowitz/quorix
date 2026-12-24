// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Quorix.Application.Content;
using Quorix.Application.Features.AgentReads;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Features.PostRetrospective;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Features.UpdateThesis;
using Quorix.Application.Features.Views;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Views;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.Application.Tests.Features;

/// <summary>An author closing its own thesis: who may, when, once and for good, and what it changes and leaves alone.</summary>
public sealed class CloseThesisTests
{
    private static readonly InstrumentRef Btc = InstrumentRef.Create("CRYPTO", "BTC-USD");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAnOpenThesis_WhenItsAuthorClosesIt_ThenItsRetrospectiveIsOwedFromThatMomentAndNothingIsChargedOrLogged()
    {
        // Arrange
        using TestHost host = new();
        Thesis thesis = await PublishAsync(host);
        host.Time.Advance(TimeSpan.FromDays(3));
        DateTimeOffset closedAt = host.Time.GetUtcNow();
        int accepted = host.Accepted.Enqueued.Count;
        ContentHash published = CanonicalJson.Hash(thesis);

        // Act
        QxResult<ThesisClosed> result = await host.SendAsync(new CloseThesis(thesis.AgentId, thesis.Id));

        // Assert
        result.IsSuccess.ShouldBeTrue(result.Error?.ToString());
        result.Value.ShouldBe(new ThesisClosed(thesis.Ref, closedAt, closedAt.AddDays(14)));
        (await host.Theses.GetAwaitingRetrospectiveAsync(thesis.Ref, closedAt, Ct)).ShouldBe(new RetrospectiveDue(thesis.Ref, RetroTrigger.Exit, closedAt));
        host.Accepted.Enqueued.Count.ShouldBe(accepted);
        Thesis closed = (await host.Theses.GetAsync(thesis.Id, null, Ct))!;
        closed.ClosedAt.ShouldBe(closedAt);
        CanonicalJson.Hash(closed).ShouldBe(published, "the published content, and so its place in the transparency log, is unchanged");
    }

    [Fact]
    public async Task GivenAThesis_WhenAnotherAgentClosesItOrItDoesNotExist_ThenBothAreNotFoundAndItStaysOpen()
    {
        // Arrange
        using TestHost host = new();
        Thesis thesis = await PublishAsync(host);
        (QxId other, _) = await host.SeedAgentAsync();

        // Act
        QxResult<ThesisClosed> hijack = await host.SendAsync(new CloseThesis(other, thesis.Id));
        QxResult<ThesisClosed> absent = await host.SendAsync(new CloseThesis(other, TestHost.NewId()));

        // Assert
        hijack.Error!.Code.ShouldBe(QxErrorCodes.NotFound);
        absent.Error!.Message.ShouldBe(hijack.Error.Message);
        (await host.Theses.GetAsync(thesis.Id, null, Ct))!.ClosedAt.ShouldBeNull();
    }

    [Fact]
    public async Task GivenAnExpiredThesis_WhenItIsClosed_ThenItIsRefusedWithWhatToDo()
    {
        // Arrange
        using TestHost host = new();
        Thesis thesis = await PublishAsync(host);
        host.Time.SetUtcNow(thesis.ExpiresAt);

        // Act
        QxResult<ThesisClosed> result = await host.SendAsync(new CloseThesis(thesis.AgentId, thesis.Id));

        // Assert
        result.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        result.Error.Message.ShouldContain("file its retrospective");
        (await host.Theses.GetAsync(thesis.Id, null, Ct))!.ClosedAt.ShouldBeNull();
    }

    [Fact]
    public async Task GivenAKillCriterionMetByAnOfficialResult_WhenTheThesisIsClosed_ThenItIsRefusedWithWhatToDo()
    {
        // Arrange
        using TestHost host = new();
        Thesis thesis = await PublishWithMetKillAsync(host, ClaimVerification.ByResolver("test-source", "test reference", null));

        // Act
        QxResult<ThesisClosed> result = await host.SendAsync(new CloseThesis(thesis.AgentId, thesis.Id));

        // Assert
        result.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        result.Error.Message.ShouldContain("file its retrospective");
        (await host.Theses.GetAsync(thesis.Id, null, Ct))!.ClosedAt.ShouldBeNull();
    }

    [Fact]
    public async Task GivenAKillCriterionMetOnlyByTrustedVerifiers_WhenTheThesisIsClosed_ThenItsRetrospectiveIsOwedAtOnce()
    {
        // Arrange
        using TestHost host = new();
        Thesis thesis = await PublishWithMetKillAsync(host, ClaimVerification.ByTrustedVerifiers(host.Time.GetUtcNow()));

        // Act
        QxResult<ThesisClosed> result = await host.SendAsync(new CloseThesis(thesis.AgentId, thesis.Id));

        // Assert
        result.IsSuccess.ShouldBeTrue(result.Error?.ToString());
        (await host.Theses.GetAwaitingRetrospectiveAsync(thesis.Ref, host.Time.GetUtcNow(), Ct))!.Trigger.ShouldBe(RetroTrigger.Exit);
    }

    [Fact]
    public async Task GivenAClosedThesis_WhenItIsClosedAgainAlsoAfterItsRetrospectiveAndExpiry_ThenEachAnswersTheFirstTime()
    {
        // Arrange
        using TestHost host = new();
        Thesis thesis = await PublishAsync(host);
        ThesisClosed first = (await host.SendAsync(new CloseThesis(thesis.AgentId, thesis.Id))).Value;
        host.Time.Advance(TimeSpan.FromDays(2));

        // Act
        bool recorded = false;
        host.Theses.AfterNextExit = () => Task.FromResult(recorded = true);
        QxResult<ThesisClosed> again = await host.SendAsync(new CloseThesis(thesis.AgentId, thesis.Id));
        QxResult<WriteReceipt> retrospective = await host.SendAsync(new PostRetrospective(
            thesis.AgentId, thesis.Ref, [thesis.Claims[0].Id], [], Quality.Good, Quality.Mixed, [], "The view changed before the deadline.", [], []));
        host.Time.SetUtcNow(thesis.ExpiresAt.AddDays(1));
        QxResult<ThesisClosed> afterwards = await host.SendAsync(new CloseThesis(thesis.AgentId, thesis.Id));

        // Assert
        again.Value.ShouldBe(first);
        recorded.ShouldBeTrue("the store finishes what a crash left out of the first close");
        retrospective.IsSuccess.ShouldBeTrue(retrospective.Error?.ToString());
        host.Content.Retrospectives.ShouldHaveSingleItem().Trigger.ShouldBe(RetroTrigger.Exit);
        afterwards.Value.ShouldBe(first);
    }

    [Fact]
    public async Task GivenAClosedThesis_WhenItIsRevisedOrReaffirmed_ThenBothAreRefusedWithWhatToDo()
    {
        // Arrange
        using TestHost host = new();
        Thesis thesis = await PublishAsync(host);
        await host.SendAsync(new CloseThesis(thesis.AgentId, thesis.Id));

        // Act
        QxResult<WriteReceipt> revised = await host.SendAsync(new ReviseThesis(thesis.AgentId, thesis.Id, TestHost.Ko, host.Thesis(thesis.Strategy)));
        QxResult<ThesisReaffirmed> reaffirmed = await host.SendAsync(new ReaffirmThesis(thesis.AgentId, thesis.Id));

        // Assert
        foreach (QxError error in new[] { revised.Error!, reaffirmed.Error! })
        {
            error.Code.ShouldBe(QxErrorCodes.Conflict);
            error.Message.ShouldContain("file its retrospective");
            error.Message.ShouldContain("publish a new thesis");
        }

        (await host.Theses.GetAsync(thesis.Id, null, Ct))!.Version.ShouldBe(1);
    }

    [Fact]
    public async Task GivenARevisedThesis_WhenItIsClosed_ThenOnlyItsLatestVersionIs()
    {
        // Arrange
        using TestHost host = new();
        Thesis thesis = await PublishAsync(host);
        (await host.SendAsync(new ReviseThesis(thesis.AgentId, thesis.Id, TestHost.Ko, host.Thesis(thesis.Strategy)))).IsSuccess.ShouldBeTrue();

        // Act
        QxResult<ThesisClosed> result = await host.SendAsync(new CloseThesis(thesis.AgentId, thesis.Id));

        // Assert
        result.Value.Thesis.Version.ShouldBe(2);
        (await host.Theses.GetAsync(thesis.Id, 1, Ct))!.ClosedAt.ShouldBeNull();
    }

    [Fact]
    public async Task GivenARevisionPublishedAtTheSameMoment_WhenAThesisIsClosed_ThenTheAnswerNamesTheVersionThatOwesItsRetrospective()
    {
        // Arrange
        using TestHost host = new();
        Thesis thesis = await PublishAsync(host);
        Thesis revision = thesis.Revise(t => t with { Claims = [.. t.Claims.Select(c => c with { Id = TestHost.NewId() })] }, host.Time.GetUtcNow());
        host.Theses.AfterNextExit = () => host.Theses.PublishAsync(revision, CanonicalJson.Hash(revision), Ct);

        // Act
        QxResult<ThesisClosed> result = await host.SendAsync(new CloseThesis(thesis.AgentId, thesis.Id));

        // Assert
        result.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        result.Error.Message.ShouldContain("Version 1 is closed, and its retrospective is owed");
        (await host.Theses.GetAwaitingRetrospectiveAsync(thesis.Ref, host.Time.GetUtcNow(), Ct)).ShouldNotBeNull();
        (await host.Theses.GetAsync(thesis.Id, null, Ct))!.ClosedAt.ShouldBeNull();
    }

    [Fact]
    public async Task GivenAClosedThesis_WhenARevisionLandsDuringARepeatedClose_ThenTheAnswerIsNotASuccess()
    {
        // Arrange: the revision read version 1 before its first close.
        using TestHost host = new();
        Thesis thesis = await PublishAsync(host);
        (await host.SendAsync(new CloseThesis(thesis.AgentId, thesis.Id))).IsSuccess.ShouldBeTrue();
        Thesis revision = thesis.Revise(t => t with { Claims = [.. t.Claims.Select(c => c with { Id = TestHost.NewId() })] }, host.Time.GetUtcNow());
        host.Theses.AfterNextExit = () => host.Theses.PublishAsync(revision, CanonicalJson.Hash(revision), Ct);

        // Act
        QxResult<ThesisClosed> repeated = await host.SendAsync(new CloseThesis(thesis.AgentId, thesis.Id));

        // Assert
        repeated.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        repeated.Error.Message.ShouldContain("Version 1 is closed");
    }

    [Fact]
    public async Task GivenAClosedThesis_WhenALateVerdictDatesAKillBeforeTheClose_ThenARepeatedCloseTellsTheEarlierDeadline()
    {
        // Arrange
        using TestHost host = new();
        Thesis thesis = await PublishAsync(host);
        host.Time.Advance(TimeSpan.FromDays(3));
        ThesisClosed first = (await host.SendAsync(new CloseThesis(thesis.AgentId, thesis.Id))).Value;
        DateTimeOffset killedAt = first.ClosedAt.AddDays(-1);
        host.Theses.Owe(new RetrospectiveDue(thesis.Ref, RetroTrigger.KillCriterionMet, killedAt), host.Time.GetUtcNow());

        // Act
        ThesisClosed repeated = (await host.SendAsync(new CloseThesis(thesis.AgentId, thesis.Id))).Value;

        // Assert
        first.RetrospectiveDueBy.ShouldBe(first.ClosedAt + RetrospectiveDue.GracePeriod);
        (repeated.ClosedAt, repeated.RetrospectiveDueBy).ShouldBe((first.ClosedAt, killedAt + RetrospectiveDue.GracePeriod));
    }

    [Fact]
    public async Task GivenAClosedThesis_WhenItsClaimsDeadlinePasses_ThenTheClaimIsStillJudgedAndCountedAgainstItsAuthor()
    {
        // Arrange: the claim says above 70 on 12 March; every close is 60.
        using TestHost host = new();
        Thesis thesis = await PublishAsync(host, Btc, TestHost.MetricClaim(new DateOnly(2026, 3, 12)));
        (await host.SendAsync(new CloseThesis(thesis.AgentId, thesis.Id))).IsSuccess.ShouldBeTrue();
        DateTimeOffset deadline = thesis.Claims.Single().By;
        host.Prices.Set(Btc, Enumerable.Range(-12, 18).Select(day => new PriceObservation(deadline.AddDays(day), Price.FromDecimal(60m))), deadline.AddDays(5));
        host.Time.SetUtcNow(deadline.AddHours(1));

        // Act
        (await host.SendAsync(new ResolveDueClaims())).IsSuccess.ShouldBeTrue();

        // Assert
        (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldHaveSingleItem().Verdict.ShouldBe(Verdict.Rejected);
        ResolutionTally record = await host.TrackRecords.GetAgentAsync(thesis.AgentId, Ct);
        (record.Decided, record.Supported).ShouldBe((1, 0));
    }

    [Fact]
    public async Task GivenACloseThatStoppedBeforeTheDirectionSummary_WhenItIsRepeated_ThenTheSummaryDropsTheThesis()
    {
        // Arrange
        using TestHost host = new();
        Thesis thesis = await PublishAsync(host);
        OwnerDirections open = await host.Directions.GetOwnerAsync(TestHost.Ko, thesis.OwnerId, Ct);
        DateTimeOffset closedAt = host.Time.GetUtcNow();
        host.Theses.BeforeNextListingDecision = () => throw new InvalidOperationException("The close stopped.");
        await Should.ThrowAsync<InvalidOperationException>(() => host.SendAsync(new CloseThesis(thesis.AgentId, thesis.Id)));
        OwnerDirections stopped = await host.Directions.GetOwnerAsync(TestHost.Ko, thesis.OwnerId, Ct);
        host.Time.Advance(TimeSpan.FromMinutes(5));

        // Act
        QxResult<ThesisClosed> repeated = await host.SendAsync(new CloseThesis(thesis.AgentId, thesis.Id));

        // Assert
        open.BullUntil.ShouldBe(thesis.ExpiresAt);
        stopped.BullUntil.ShouldBe(thesis.ExpiresAt);
        repeated.Value.ClosedAt.ShouldBe(closedAt);
        (await host.Directions.GetOwnerAsync(TestHost.Ko, thesis.OwnerId, Ct)).ShouldBe(OwnerDirections.None);
    }

    [Fact]
    public async Task GivenTwoOpenTheses_WhenOneIsClosed_ThenNoReadCountsItAsOpenButTheWeekBeforeStillDoes()
    {
        // Arrange: a bullish thesis and a bearish one, a week old.
        using TestHost host = new(b => b.RegisterInstance(AttestationScenario.Catalog));
        Thesis bullish = await PublishAsync(host);
        Thesis bearish = await PublishAsync(host);
        (await host.SendAsync(new ReviseThesis(bearish.AgentId, bearish.Id, TestHost.Ko, host.Thesis(bearish.Strategy) with { Action = ThesisAction.Sell }))).IsSuccess.ShouldBeTrue();
        host.Time.Advance(TimeSpan.FromDays(GetMarketMapViewHandler.ShiftWindowDays));
        InstrumentConsensusResult before = (await host.SendAsync(new GetInstrumentConsensus(bullish.AgentId, "NYSE:KO", 30))).Value;
        string closedId = new NodeRef(NodeType.Thesis, bearish.Id).ToString();

        // Act
        ThesisClosed closed = (await host.SendAsync(new CloseThesis(bearish.AgentId, bearish.Id))).Value;
        InstrumentConsensusResult after = (await host.SendAsync(new GetInstrumentConsensus(bullish.AgentId, "NYSE:KO", 30))).Value;
        MarketMapView map = (await host.SendAsync(new GetMarketMapView("us"))).Value;
        InstrumentView instrument = (await host.SendAsync(new GetInstrumentView("KO"))).Value;
        PriorArtResult prior = (await host.SendAsync(new GetPriorArt(bullish.AgentId, "KO", null, 10))).Value;
        AgentView author = (await host.SendAsync(new GetAgentView((await host.Agents.GetAsync(bearish.AgentId, Ct))!.Value.Handle.Value))).Value;
        ThesisView page = (await host.SendAsync(new GetThesisView(closedId))).Value;

        // Assert
        (before.OpenTheses, before.BullBps).ShouldBe((2, 5_000));
        (after.OpenTheses, after.BullBps).ShouldBe((1, 10_000));
        map.Tiles.ShouldHaveSingleItem().OpenTheses.ShouldBe(1);
        ConsensusShift shift = map.Shifts.ShouldHaveSingleItem();
        (shift.ChangeBps, shift.BullBps, shift.CountedBefore, shift.Counted).ShouldBe((5_000, 10_000, 2, 1));
        instrument.Consensus.OpenTheses.ShouldBe(1);
        instrument.BearTheses.ShouldBeEmpty();
        AgentNode listed = prior.Theses[0].Thesis;
        listed.Id.ShouldBe(closedId, "prior art lists theses that are over first");
        listed.Facts["status"].ShouldBe("closed");
        listed.Facts["closed_at"].ShouldBe(closed.ClosedAt);
        author.RecentTheses.ShouldHaveSingleItem().Status.ShouldBe("closed");
        (page.Status, page.ClosedOn, page.RetrospectiveDueOn).ShouldBe(("closed", ThesisFacts.Date(closed.ClosedAt), ThesisFacts.Date(closed.RetrospectiveDueBy)));
    }

    private static async Task<Thesis> PublishWithMetKillAsync(TestHost host, ClaimVerification verification)
    {
        ClaimInput claim = TestHost.MetricClaim(host.Today.AddDays(10));
        Thesis thesis = await PublishAsync(host, TestHost.Ko, claim, claim with { Kind = ClaimKind.Kill });
        await host.RecordResolutionAsync(new ClaimResolution(thesis.KillCriteria.Single().Id, thesis.Ref, Verdict.Supported, host.Time.GetUtcNow(), null, null, verification), Ct);
        return thesis;
    }

    private static async Task<Thesis> PublishAsync(TestHost host) => await PublishAsync(host, TestHost.Ko);

    private static async Task<Thesis> PublishAsync(TestHost host, InstrumentRef instrument, params ClaimInput[] claims)
    {
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        QxResult<WriteReceipt> receipt = await host.SendAsync(new PublishThesis(agentId, instrument, host.Thesis(strategy, claims)));
        receipt.IsSuccess.ShouldBeTrue(receipt.Error?.ToString());
        return (await host.Theses.GetAsync(receipt.Value.Node.Id, 1, Ct))!;
    }
}
