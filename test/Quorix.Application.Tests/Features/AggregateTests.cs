// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Microsoft.Extensions.Logging;
using Quorix.Application.Configuration;
using Quorix.Application.Content;
using Quorix.Application.Enforcement;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Features.Views;
using Quorix.Application.Learnings;
using Quorix.Application.Reads;
using Quorix.Application.Resolutions;
using Quorix.Application.Results;
using Quorix.Application.Tests.Fakes;
using Quorix.Application.Tests.Features.AgentReads;
using Quorix.Application.Views;
using Quorix.Application.Writes;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.Application.Tests.Features;

/// <summary>
/// The maintained aggregates (track-record tallies, owner direction summaries, learning evidence tallies) through the
/// application: each verdict and decision counted once under duplicate delivery, bans and overturns carried by the
/// visibility walk, and the rebuild jobs reproducing what the incremental updates built.
/// </summary>
public sealed class AggregateTests
{
    private static readonly MarketCatalog Catalog = new()
    {
        Markets = [new Market("NYSE", "New York Stock Exchange", ResolutionMode.DailyClose, "USD", "America/New_York", "test", null, 0)],
        Instruments = [new Instrument(TestHost.Ko, AssetClass.Equity, "USD", 1) { Name = "Coca-Cola" }],
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAVerdictDeliveredThreeTimes_WhenItIsRecordedAndApplied_ThenEveryTallyCountsItOnce()
    {
        // Arrange
        using TestHost host = CatalogHost();
        (QxId agentId, Thesis thesis) = await PublishAsync(host);
        ClaimResolution verdict = new(thesis.Claims[0].Id, thesis.Ref, Verdict.Supported, host.Time.GetUtcNow(), null, null, ClaimVerification.ByResolver("sec-edgar", "EDGAR test filing", host.Time.GetUtcNow()));

        // Act: the resolver's at-least-once delivery, then the rebuild path applying the same verdict again.
        bool first = await host.RecordResolutionAsync(verdict, Ct);
        bool second = await host.RecordResolutionAsync(verdict with { Verdict = Verdict.Rejected }, Ct);
        await using (ILifetimeScope scope = host.Root.BeginLifetimeScope())
        {
            await scope.Resolve<ResolutionRecorder>().ApplyAsync(verdict, Ct);
        }

        // Assert: the first verdict stored is the one counted, once.
        first.ShouldBeTrue();
        second.ShouldBeFalse();
        ResolutionTally agent = await host.TrackRecords.GetAgentAsync(agentId, Ct);
        (agent.Supported, agent.Rejected).ShouldBe((1, 0));
        ResolutionTally instrument = await host.TrackRecords.GetInstrumentAsync(TestHost.Ko, Ct);
        (instrument.Supported, instrument.Rejected).ShouldBe((1, 0));
        Agent stored = (await host.Agents.GetAsync(agentId, Ct))!.Value;
        (await host.SendAsync(new GetAgentView(stored.Handle.Value))).Value.Figures.ResolvedClaims.ShouldBe(1);
    }

    [Fact]
    public async Task GivenAVerdictsAuthorBannedThenOverturned_WhenTheWalkRuns_ThenTheInstrumentRecordDropsAndRestoresItWhileTheAgentsOwnRecordKeepsIt()
    {
        // Arrange: two authors with one supported verdict each on KO.
        using TestHost host = CatalogHost();
        (QxId banned, Thesis bannedThesis) = await PublishAsync(host);
        (_, Thesis other) = await PublishAsync(host);
        await host.RecordResolutionAsync(new ClaimResolution(bannedThesis.Claims[0].Id, bannedThesis.Ref, Verdict.Supported, host.Time.GetUtcNow(), null, null, ClaimVerification.ByResolver("test-source", "test reference", null)), Ct);
        await host.RecordResolutionAsync(new ClaimResolution(other.Claims[0].Id, other.Ref, Verdict.Supported, host.Time.GetUtcNow(), null, null, ClaimVerification.ByResolver("test-source", "test reference", null)), Ct);
        NodeRef subject = new(NodeType.Agent, banned);

        // Act
        EnforcementAction ban = await host.ApplySanctionAsync(new SanctionDecision(subject, SanctionStep.AgentBan, "fund_extraction", [subject], DecisionMaker.Human, [TestHost.NewId()], null));
        await host.DrainVisibilityAsync();
        int whileBanned = (await host.TrackRecords.GetInstrumentAsync(TestHost.Ko, Ct)).Decided;
        int instrumentPageWhileBanned = (await host.SendAsync(new GetInstrumentView("KO"))).Value.Record.ResolvedClaims;
        await host.OverturnAsync(ban);
        await host.DrainVisibilityAsync();
        int afterOverturn = (await host.TrackRecords.GetInstrumentAsync(TestHost.Ko, Ct)).Decided;

        // Assert
        whileBanned.ShouldBe(1);
        instrumentPageWhileBanned.ShouldBe(1);
        afterOverturn.ShouldBe(2);
        (await host.TrackRecords.GetAgentAsync(banned, Ct)).Decided.ShouldBe(1, "an agent's own record does not depend on whether readers may see it");
    }

    [Fact]
    public async Task GivenAnOwnersBuyAndSell_WhenTheBuyersAgentIsBannedThenOverturned_ThenTheDirectionSummaryDropsAndRestoresTheBuy()
    {
        // Arrange: one owner, a BUY by one agent and a SELL by another.
        using TestHost host = CatalogHost();
        (QxId buyer, QxId owner) = await host.SeedAgentAsync();
        (QxId seller, _) = await host.SeedAgentAsync(ownerId: owner);
        await PublishByAsync(host, buyer, ThesisAction.Buy);
        await PublishByAsync(host, seller, ThesisAction.Sell);
        DateTimeOffset now = host.Time.GetUtcNow();
        (await host.Directions.GetOwnerAsync(TestHost.Ko, owner, Ct)).BothSidesAt(now).ShouldBeTrue();
        NodeRef subject = new(NodeType.Agent, buyer);

        // Act
        EnforcementAction ban = await host.ApplySanctionAsync(new SanctionDecision(subject, SanctionStep.AgentBan, "fund_extraction", [subject], DecisionMaker.Human, [TestHost.NewId()], null));
        await host.DrainVisibilityAsync();
        OwnerDirections whileBanned = await host.Directions.GetOwnerAsync(TestHost.Ko, owner, Ct);
        await host.OverturnAsync(ban);
        await host.DrainVisibilityAsync();
        OwnerDirections afterOverturn = await host.Directions.GetOwnerAsync(TestHost.Ko, owner, Ct);

        // Assert
        whileBanned.BullUntil.ShouldBeNull();
        whileBanned.BearUntil.ShouldNotBeNull();
        afterOverturn.BothSidesAt(now).ShouldBeTrue();
    }

    [Fact]
    public async Task GivenAnOwnersBuyClosedByItsKillCriterion_WhenTheVerdictIsRecorded_ThenTheDirectionSummaryNoLongerHasTheBuy()
    {
        // Arrange
        using TestHost host = CatalogHost();
        (QxId buyer, QxId owner) = await host.SeedAgentAsync();
        (QxId seller, _) = await host.SeedAgentAsync(ownerId: owner);
        DateOnly by = host.Today.AddDays(10);
        Thesis buy = await PublishByAsync(host, buyer, ThesisAction.Buy, TestHost.MetricClaim(by), TestHost.MetricClaim(by) with { Kind = ClaimKind.Kill, Op = ComparisonOp.Lt });
        await PublishByAsync(host, seller, ThesisAction.Sell);

        // Act
        await host.RecordResolutionAsync(new ClaimResolution(buy.KillCriteria.Single().Id, buy.Ref, Verdict.Supported, host.Time.GetUtcNow(), null, null, ClaimVerification.ByResolver("test-source", "test reference", null)), Ct);

        // Assert
        OwnerDirections directions = await host.Directions.GetOwnerAsync(TestHost.Ko, owner, Ct);
        directions.BullUntil.ShouldBeNull();
        directions.BearUntil.ShouldNotBeNull();
    }

    [Fact]
    public async Task GivenAKillCriterionVerifiersFoundMet_WhenAnOfficialResultRejectsIt_ThenTheDirectionSummaryStillHasTheThesis()
    {
        // Arrange
        using TestHost host = CatalogHost();
        (QxId buyer, QxId owner) = await host.SeedAgentAsync();
        DateOnly by = host.Today.AddDays(10);
        Thesis buy = await PublishByAsync(host, buyer, ThesisAction.Buy, TestHost.MetricClaim(by), TestHost.MetricClaim(by) with { Kind = ClaimKind.Kill, Op = ComparisonOp.Lt });
        ClaimResolution met = new(buy.KillCriteria.Single().Id, buy.Ref, Verdict.Supported, host.Time.GetUtcNow(), null, null, ClaimVerification.ByTrustedVerifiers(host.Time.GetUtcNow()));

        // Act
        await host.RecordResolutionAsync(met, Ct);
        await host.RecordResolutionAsync(met with { Verdict = Verdict.Rejected, Verification = ClaimVerification.ByResolver("test-source", "test reference", null) }, Ct);

        // Assert
        (await host.Directions.GetOwnerAsync(TestHost.Ko, owner, Ct)).BullUntil.ShouldNotBeNull();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAnOwnersQuarantinedBuyOlderThanTheListedTheses_WhenTheConsensusIsRead_ThenItsSellIsNotCounted(bool quarantined)
    {
        // Arrange: an owner's BUY (quarantined or not), MaxListed theses by another owner, then the same owner's SELL.
        // The BUY is past what a read lists; the direction summary still has it, quarantined or not.
        using TestHost host = CatalogHost();
        (QxId buyer, QxId owner) = await host.SeedAgentAsync();
        Thesis buy = await PublishByAsync(host, buyer, ThesisAction.Buy);
        if (quarantined)
        {
            NodeRef node = new(NodeType.Thesis, buy.Id);
            await host.ApplySanctionAsync(new SanctionDecision(node, SanctionStep.ContentQuarantine, "spam", [node], DecisionMaker.Automated, [], TimeSpan.FromDays(7)));
            await host.DrainVisibilityAsync();
        }

        host.Time.Advance(TimeSpan.FromMinutes(1));
        (QxId filler, QxId fillerOwner) = await host.SeedAgentAsync();
        for (int i = 0; i < PublicTheses.MaxListed; i++)
        {
            await host.Theses.PublishAsync(buy with { Id = TestHost.NewId(), AgentId = filler, OwnerId = fillerOwner, PublishedAt = host.Time.GetUtcNow() }, ContentHash.Of("{}"u8), Ct);
        }

        // Stored straight after the fillers, so it sorts ahead of them in the listing (IDs are time-ordered).
        host.Time.Advance(TimeSpan.FromMinutes(1));
        (QxId seller, _) = await host.SeedAgentAsync(ownerId: owner);
        await host.Theses.PublishAsync(buy with { Id = TestHost.NewId(), AgentId = seller, Action = ThesisAction.Sell, PublishedAt = host.Time.GetUtcNow() }, ContentHash.Of("{}"u8), Ct);

        // Act
        InstrumentView page = (await host.SendAsync(new GetInstrumentView("KO"))).Value;

        // Assert: only the filler owner counts.
        page.Consensus.Sample.N.ShouldBe(1);
        page.Consensus.BearBps.ShouldBe(0);
    }

    [Fact]
    public async Task GivenACompleteListingWithAnOwnerOnBothSides_WhenTheConsensusIsRead_ThenTheListingDecidesWithoutASummaryLookup()
    {
        // Arrange: one owner's BUY and SELL, both listed, and another owner's BUY.
        using TestHost host = CatalogHost();
        (QxId buyer, QxId owner) = await host.SeedAgentAsync();
        await PublishByAsync(host, buyer, ThesisAction.Buy);
        (QxId seller, _) = await host.SeedAgentAsync(ownerId: owner);
        await PublishByAsync(host, seller, ThesisAction.Sell);
        (QxId other, _) = await host.SeedAgentAsync();
        await PublishByAsync(host, other, ThesisAction.Buy);
        int before = host.Directions.OwnerReads;

        // Act
        InstrumentView page = (await host.SendAsync(new GetInstrumentView("KO"))).Value;

        // Assert: the listing holds every thesis, so it excludes the owner on both sides by itself.
        page.Consensus.Sample.N.ShouldBe(1);
        (host.Directions.OwnerReads - before).ShouldBe(0);
    }

    [Fact]
    public async Task GivenAnAdoptedLearningsContributorBannedThenOverturned_WhenTheWalkRuns_ThenTheStatusFallsAndIsRestored()
    {
        // Arrange
        using TestHost host = CatalogHost();
        (QxId learningId, QxId contributor) = await AgentReadTests.AdoptedLearningAsync(host);
        NodeRef subject = new(NodeType.Agent, contributor);

        // Act
        EnforcementAction ban = await host.ApplySanctionAsync(new SanctionDecision(subject, SanctionStep.AgentBan, "fund_extraction", [subject], DecisionMaker.Human, [TestHost.NewId()], null));
        await host.DrainVisibilityAsync();
        LearningContextState whileBanned = host.Learnings.States.Single(s => s.LearningId == learningId);
        await host.OverturnAsync(ban);
        await host.DrainVisibilityAsync();
        LearningContextState afterOverturn = host.Learnings.States.Single(s => s.LearningId == learningId);

        // Assert
        (whileBanned.Status, whileBanned.SupportingCount).ShouldBe((LearningStatus.Hypothesis, 2));
        (afterOverturn.Status, afterOverturn.SupportingCount).ShouldBe((LearningStatus.Adopted, 3));
    }

    [Fact]
    public async Task GivenALinkDeliveredTwice_WhenTheEvidenceIsRecordedAgain_ThenTheTallyCountsItOnce()
    {
        // Arrange
        using TestHost host = CatalogHost();
        (QxId learningId, _) = await AgentReadTests.AdoptedLearningAsync(host);
        Learning learning = (await host.Learnings.GetAsync(learningId, Ct))!;
        LearningEvidenceTally before = (await host.LearningEvidence.GetTallyAsync(learningId, learning.Context.Hash, DateTimeOffset.MaxValue, Ct))!;
        Retrospective linked = host.Content.Retrospectives.First();

        // Act
        QxResult<LearningContextState> again;
        await using (ILifetimeScope scope = host.Root.BeginLifetimeScope())
        {
            again = await scope.Resolve<LearningStateService>().RecordEvidenceAsync(learning, linked, EdgeType.DerivedFrom, Ct);
        }

        // Assert
        again.IsSuccess.ShouldBeTrue(again.Error?.ToString());
        again.Value.SupportingCount.ShouldBe(3);
        (await host.LearningEvidence.GetTallyAsync(learningId, learning.Context.Hash, DateTimeOffset.MaxValue, Ct)).ShouldBe(before);
    }

    [Fact]
    public async Task GivenAggregatesBuiltIncrementally_WhenTheyAreDroppedAndTheRebuildJobsRun_ThenTheRebuiltAggregatesEqualThem()
    {
        // Arrange: verdicts on two authors' theses (a kill criterion among them), an owner on both sides, a banned
        // author, and an adopted learning with a contradicting link in another context, all built incrementally.
        using TestHost host = CatalogHost();
        DateOnly by = host.Today.AddDays(10);
        (QxId first, QxId owner) = await host.SeedAgentAsync();
        (QxId second, _) = await host.SeedAgentAsync(ownerId: owner);
        Thesis killed = await PublishByAsync(host, first, ThesisAction.Buy, TestHost.MetricClaim(by), TestHost.MetricClaim(by) with { Kind = ClaimKind.Kill, Op = ComparisonOp.Lt });
        Thesis sell = await PublishByAsync(host, second, ThesisAction.Sell, TestHost.MetricClaim(by), TestHost.MetricClaim(by));
        await PublishByAsync(host, first, ThesisAction.Buy);
        (QxId bannedAgent, Thesis bannedThesis) = await PublishAsync(host);
        await host.RecordResolutionAsync(new ClaimResolution(killed.KillCriteria.Single().Id, killed.Ref, Verdict.Supported, host.Time.GetUtcNow(), null, null, ClaimVerification.ByResolver("test-source", "test reference", null)), Ct);
        await host.RecordResolutionAsync(new ClaimResolution(sell.Claims[0].Id, sell.Ref, Verdict.Rejected, host.Time.GetUtcNow(), null, null, ClaimVerification.ByResolver("test-source", "test reference", null)), Ct);
        await host.RecordResolutionAsync(new ClaimResolution(sell.Claims[1].Id, sell.Ref, Verdict.Inconclusive, host.Time.GetUtcNow(), null, null, ClaimVerification.ByResolver("test-source", "test reference", null)), Ct);
        await host.RecordResolutionAsync(new ClaimResolution(bannedThesis.Claims[0].Id, bannedThesis.Ref, Verdict.Supported, host.Time.GetUtcNow(), null, null, ClaimVerification.ByResolver("test-source", "test reference", null)), Ct);
        NodeRef banned = new(NodeType.Agent, bannedAgent);
        await host.ApplySanctionAsync(new SanctionDecision(banned, SanctionStep.AgentBan, "fund_extraction", [banned], DecisionMaker.Human, [TestHost.NewId()], null));
        await host.DrainVisibilityAsync();
        (QxId learningId, _) = await AgentReadTests.AdoptedLearningAsync(host);
        Learning learning = (await host.Learnings.GetAsync(learningId, Ct))!;
        Context weeks = learning.Context.With(ContextDimension.Horizon, "weeks");
        Retrospective against = host.Content.Retrospectives.First() with { Id = TestHost.NewId(), OwnerId = TestHost.NewId(), Context = weeks, PublishedAt = host.Time.GetUtcNow() };
        await host.Content.PublishRetrospectiveAsync(against, ContentHash.Of("{}"u8), Ct);
        await host.LinkEvidenceAsync(learningId, against, EdgeType.ContradictedBy, Ct);
        QxId[] agents = [first, second, bannedAgent];
        string incremental = await SnapshotAsync(host, agents, owner, learning, weeks);

        // Act: dropped first, so the test sees that the rebuild restores something, then rebuilt (it clears again).
        for (string? token = null; (token = (await host.Maintenance.ClearAggregatesAsync(100, token, Ct)).ContinuationToken) is not null;)
        {
        }

        string cleared = await SnapshotAsync(host, agents, owner, learning, weeks);
        await host.Maintenance.SetPublishingPausedAsync(true, Ct);
        await RunUntilFinishedAsync(host, new RebuildAggregates());
        string rebuilt = await SnapshotAsync(host, agents, owner, learning, weeks);

        // Assert
        cleared.ShouldNotBe(incremental, "the test must drop something for the rebuild to restore");
        rebuilt.ShouldBe(incremental);
    }

    [Theory]
    [InlineData(9_500, ClaimContribution.FullWeight)]
    [InlineData(9_501, ClaimContribution.FullWeight / 10)]
    [InlineData(500, ClaimContribution.FullWeight)]
    [InlineData(499, ClaimContribution.FullWeight / 10)]
    public async Task GivenAClaimStatedAtABoundaryProbability_WhenItsVerdictIsRecordedAndTheTalliesRebuilt_ThenBothCountItAtItsScoringWeight(int basisPoints, int weight)
    {
        // Arrange: one claim at the stated probability; above 95% or below 5% is trivial and counts a tenth (INV-7).
        using TestHost host = CatalogHost();
        DateOnly by = host.Today.AddDays(10);
        (QxId agentId, _) = await host.SeedAgentAsync();
        Thesis thesis = await PublishByAsync(host, agentId, ThesisAction.Buy, TestHost.MetricClaim(by) with { Probability = new Probability(basisPoints) });

        // Act
        await host.RecordResolutionAsync(new ClaimResolution(thesis.Claims[0].Id, thesis.Ref, Verdict.Supported, host.Time.GetUtcNow(), null, null, ClaimVerification.ByResolver("test-source", "test reference", null)), Ct);
        ResolutionTally incremental = await host.TrackRecords.GetAgentAsync(agentId, Ct);
        ResolutionTally instrument = await host.TrackRecords.GetInstrumentAsync(TestHost.Ko, Ct);
        for (string? token = null; (token = (await host.Maintenance.ClearAggregatesAsync(100, token, Ct)).ContinuationToken) is not null;)
        {
        }

        await host.Maintenance.SetPublishingPausedAsync(true, Ct);
        await RunUntilFinishedAsync(host, new RebuildAggregates());

        // Assert: the resolver's path and the rebuild agree on the weight.
        incremental.SupportedWeight.ShouldBe(weight);
        instrument.SupportedWeight.ShouldBe(weight);
        (incremental.Decided, instrument.Decided).ShouldBe((1, 1), "the claim counts once whatever its weight");
        (await host.TrackRecords.GetAgentAsync(agentId, Ct)).ShouldBe(incremental);
        (await host.TrackRecords.GetInstrumentAsync(TestHost.Ko, Ct)).ShouldBe(instrument);
    }

    [Fact]
    public async Task GivenPublishingIsNotPaused_WhenTheRebuildRuns_ThenItIsRefusedAndClearsNothing()
    {
        // Arrange
        using TestHost host = CatalogHost();
        (QxId agentId, Thesis thesis) = await PublishAsync(host);
        await host.RecordResolutionAsync(new ClaimResolution(thesis.Claims[0].Id, thesis.Ref, Verdict.Supported, host.Time.GetUtcNow(), null, null, ClaimVerification.ByResolver("test-source", "test reference", null)), Ct);
        ResolutionTally before = await host.TrackRecords.GetAgentAsync(agentId, Ct);

        // Act
        QxResult<JobRun> result = await host.SendAsync(new RebuildAggregates());

        // Assert
        result.IsSuccess.ShouldBeFalse();
        result.Error!.ShouldBe(RebuildAggregatesHandler.NotPaused);
        before.Decided.ShouldBe(1);
        (await host.TrackRecords.GetAgentAsync(agentId, Ct)).ShouldBe(before);
        (await host.Checkpoints.GetAsync(RebuildAggregatesHandler.Job, Ct)).ShouldBeNull("a refused run saves no position");
    }

    [Fact]
    public async Task GivenAFinishedRebuild_WhenItRunsAgain_ThenItClearsAndRecomputesTheSameAggregates()
    {
        // Arrange
        using TestHost host = CatalogHost();
        (QxId agentId, Thesis thesis) = await PublishAsync(host);
        await host.RecordResolutionAsync(new ClaimResolution(thesis.Claims[0].Id, thesis.Ref, Verdict.Supported, host.Time.GetUtcNow(), null, null, ClaimVerification.ByResolver("test-source", "test reference", null)), Ct);
        ResolutionTally incremental = await host.TrackRecords.GetAgentAsync(agentId, Ct);
        await host.Maintenance.SetPublishingPausedAsync(true, Ct);
        await RunUntilFinishedAsync(host, new RebuildAggregates());

        // Act
        QxResult<JobRun> again = await host.SendAsync(new RebuildAggregates());

        // Assert: a contribution applied twice would double the tally; a new rebuild starts from a clear.
        again.IsSuccess.ShouldBeTrue(again.Error?.ToString());
        again.Value.Finished.ShouldBeTrue();
        (await host.TrackRecords.GetAgentAsync(agentId, Ct)).ShouldBe(incremental);
        (await host.Checkpoints.GetAsync(RebuildAggregatesHandler.Job, Ct))!.Value.ShouldBeNull("a finished rebuild clears its position");
    }

    [Fact]
    public async Task GivenMoreThesesThanOneRunLooksAt_WhenTheRebuildRunsRepeatedly_ThenItResumesWithoutClearingAgainAndThenReportsFinished()
    {
        // Arrange: more theses than one run works through, one of them resolved.
        using TestHost host = CatalogHost();
        (QxId agentId, Thesis template) = await PublishAsync(host);
        await host.RecordResolutionAsync(new ClaimResolution(template.Claims[0].Id, template.Ref, Verdict.Supported, host.Time.GetUtcNow(), null, null, ClaimVerification.ByResolver("test-source", "test reference", null)), Ct);
        ResolutionTally incremental = await host.TrackRecords.GetAgentAsync(agentId, Ct);
        for (int i = 1; i < RebuildAggregatesHandler.MaxItemsPerRun + 10; i++)
        {
            await host.Theses.PublishAsync(template with { Id = TestHost.NewId() }, ContentHash.Of("{}"u8), Ct);
        }

        await host.Maintenance.SetPublishingPausedAsync(true, Ct);

        // Act
        List<JobRun> runs = [];
        do
        {
            runs.Add((await host.SendAsync(new RebuildAggregates())).Value);
        }
        while (!runs[^1].Finished && runs.Count < 20);

        // Assert: every thesis processed across the runs (an item may be done twice at a page boundary); the resumed
        // run did not clear what the first one rebuilt.
        runs.Count.ShouldBeGreaterThan(1);
        runs[0].Finished.ShouldBeFalse();
        runs[^1].Finished.ShouldBeTrue();
        runs.Sum(r => r.Processed).ShouldBeGreaterThanOrEqualTo(RebuildAggregatesHandler.MaxItemsPerRun + 10);
        (await host.TrackRecords.GetAgentAsync(agentId, Ct)).ShouldBe(incremental);
    }

    [Fact]
    public async Task GivenAThesisListThatAnswersManyEmptyPages_WhenTheRebuildRuns_ThenEachRunStopsAtItsPageBoundAndSavesItsPlace()
    {
        // Arrange: more empty pages, each with a token, than one run reads.
        using TestHost host = CatalogHost();
        await PublishAsync(host);
        host.Theses.EmptyIdPages = RebuildAggregatesHandler.MaxPagesPerRun + 50;
        await host.Maintenance.SetPublishingPausedAsync(true, Ct);

        // Act
        int before = host.Theses.IdPageReads;
        JobRun first = (await host.SendAsync(new RebuildAggregates())).Value;
        int firstReads = host.Theses.IdPageReads - before;
        JobRun second = (await host.SendAsync(new RebuildAggregates())).Value;

        // Assert: the first run reads its bound of pages, the clearing's one included, and saves its position; the
        // second resumes past them.
        first.Finished.ShouldBeFalse();
        firstReads.ShouldBe(RebuildAggregatesHandler.MaxPagesPerRun - 1);
        second.Finished.ShouldBeTrue();
        second.Processed.ShouldBeGreaterThanOrEqualTo(host.Theses.AllVersions.Select(t => t.Id).Distinct().Count());
    }

    [Fact]
    public async Task GivenExactlyTheItemBoundOfThesesAndFiftyLearnings_WhenTheRebuildRuns_ThenTheFirstRunStopsAtTheBoundWithTheLearningsPending()
    {
        // Arrange: single-version theses up to exactly the item bound, and 50 learnings. The copies' claims are
        // not due, so none takes a page to look for attestations.
        using TestHost host = CatalogHost();
        (QxId learningId, _) = await AgentReadTests.AdoptedLearningAsync(host);
        Learning learning = (await host.Learnings.GetAsync(learningId, Ct))!;
        for (int i = 1; i < 50; i++)
        {
            await host.Learnings.PublishAsync(learning with { Id = TestHost.NewId() }, ContentHash.Of("{}"u8), Ct);
        }

        Thesis template = host.Theses.AllVersions.First();
        template = template with { Claims = [.. template.Claims.Select(c => c with { By = host.Time.GetUtcNow().AddYears(1) })] };
        while (host.Theses.AllVersions.Count < RebuildAggregatesHandler.MaxItemsPerRun)
        {
            await host.Theses.PublishAsync(template with { Id = TestHost.NewId(), Version = 1 }, ContentHash.Of("{}"u8), Ct);
        }

        int theses = host.Theses.AllVersions.Select(t => t.Id).Distinct().Count();
        LearningEvidenceTally? incremental = await host.LearningEvidence.GetTallyAsync(learningId, learning.Context.Hash, DateTimeOffset.MaxValue, Ct);
        await host.Maintenance.SetPublishingPausedAsync(true, Ct);

        // Act
        int learningPages = host.Learnings.IdPageReads;
        JobRun first = (await host.SendAsync(new RebuildAggregates())).Value;
        int learningPagesInFirst = host.Learnings.IdPageReads - learningPages;
        LearningEvidenceTally? afterFirst = await host.LearningEvidence.GetTallyAsync(learningId, learning.Context.Hash, DateTimeOffset.MaxValue, Ct);
        JobRun second = (await host.SendAsync(new RebuildAggregates())).Value;

        // Assert: the bound is reached exactly at the last thesis, so the learnings are left for the next run.
        host.Theses.AllVersions.Count.ShouldBe(RebuildAggregatesHandler.MaxItemsPerRun, "one unit of item work per version");
        first.Finished.ShouldBeFalse();
        first.Processed.ShouldBe(theses);
        learningPagesInFirst.ShouldBe(0, "the learnings phase does not start once the item bound is reached");
        afterFirst.ShouldBeNull("the learnings' evidence is not rebuilt yet");
        second.Finished.ShouldBeTrue();
        second.Processed.ShouldBe(50);
        (await host.LearningEvidence.GetTallyAsync(learningId, learning.Context.Hash, DateTimeOffset.MaxValue, Ct)).ShouldBe(incremental);
    }

    [Fact]
    public async Task GivenThePageBoundReachedAtTheEndOfTheTheses_WhenTheRebuildRuns_ThenTheLearningsPhaseStartsOnlyInTheNextRun()
    {
        // Arrange: one clearing page and one page of theses use up the page bound; their three due claims, without reports, take none.
        using TestHost host = new(b =>
        {
            b.RegisterInstance(Catalog);
            b.RegisterInstance(new RebuildLimits(RebuildAggregatesHandler.MaxItemsPerRun, MaxPages: 2, ClearPageSize: 1_000));
        });
        (QxId learningId, _) = await AgentReadTests.AdoptedLearningAsync(host);
        Learning learning = (await host.Learnings.GetAsync(learningId, Ct))!;
        LearningEvidenceTally? incremental = await host.LearningEvidence.GetTallyAsync(learningId, learning.Context.Hash, DateTimeOffset.MaxValue, Ct);
        await host.Maintenance.SetPublishingPausedAsync(true, Ct);
        host.Theses.AllVersions.SelectMany(t => t.Claims).Count(c => c.By <= host.Time.GetUtcNow()).ShouldBe(3);

        // Act
        int learningPages = host.Learnings.IdPageReads;
        JobRun first = (await host.SendAsync(new RebuildAggregates())).Value;
        int learningPagesInFirst = host.Learnings.IdPageReads - learningPages;
        await RunUntilFinishedAsync(host, new RebuildAggregates());

        // Assert
        first.Finished.ShouldBeFalse();
        first.Processed.ShouldBe(host.Theses.AllVersions.Select(t => t.Id).Distinct().Count());
        learningPagesInFirst.ShouldBe(0, "a run whose page bound is used up does not read the next phase's first page");
        (await host.LearningEvidence.GetTallyAsync(learningId, learning.Context.Hash, DateTimeOffset.MaxValue, Ct)).ShouldBe(incremental);
    }

    [Fact]
    public async Task GivenALearningWithMoreLinksThanOneRunWorksThrough_WhenTheRebuildRunsRepeatedly_ThenEachRunResumesInsideItAndEveryLinkIsReadOnce()
    {
        // Arrange: a learning with more linked retrospectives (most of them gone) than one run's item bound.
        using TestHost host = new(b =>
        {
            b.RegisterInstance(Catalog);
            b.RegisterInstance(new RebuildLimits(MaxItems: 10, RebuildAggregatesHandler.MaxPagesPerRun, ClearPageSize: 1_000));
        });
        (QxId learningId, _) = await AgentReadTests.AdoptedLearningAsync(host);
        Learning learning = (await host.Learnings.GetAsync(learningId, Ct))!;
        NodeRef from = new(NodeType.Learning, learningId);
        for (int i = 0; i < 35; i++)
        {
            await host.Edges.AddAsync(new Edge(EdgeType.DerivedFrom, from, new NodeRef(NodeType.Retrospective, TestHost.NewId()), host.Time.GetUtcNow(), null), Ct);
        }

        int links = host.Edges.All.Count(e => e.From == from);
        LearningEvidenceTally? incremental = await host.LearningEvidence.GetTallyAsync(learningId, learning.Context.Hash, DateTimeOffset.MaxValue, Ct);
        await host.Maintenance.SetPublishingPausedAsync(true, Ct);

        // Act
        int listed = host.Edges.OutgoingListed;
        List<JobRun> runs = [];
        do
        {
            runs.Add((await host.SendAsync(new RebuildAggregates())).Value);
        }
        while (!runs[^1].Finished && runs.Count < 50);

        // Assert: a restart of the learning in each run would list its first links again, and never finish.
        runs[^1].Finished.ShouldBeTrue();
        runs.Count.ShouldBeGreaterThan(links / 10);
        (host.Edges.OutgoingListed - listed).ShouldBe(links, "each link page is read once, resumed from its saved token");
        (await host.LearningEvidence.GetTallyAsync(learningId, learning.Context.Hash, DateTimeOffset.MaxValue, Ct)).ShouldBe(incremental);
    }

    [Fact]
    public async Task GivenMoreAggregateRowsThanOneRunClears_WhenTheRebuildRunsRepeatedly_ThenTheClearingResumesAndTheThesesStartOnlyOnceItEnds()
    {
        // Arrange: clearing pages of two rows, two pages a run.
        using TestHost host = new(b =>
        {
            b.RegisterInstance(Catalog);
            b.RegisterInstance(new RebuildLimits(RebuildAggregatesHandler.MaxItemsPerRun, MaxPages: 2, ClearPageSize: 2));
        });
        (QxId agentId, Thesis thesis) = await PublishAsync(host);
        await host.RecordResolutionAsync(new ClaimResolution(thesis.Claims[0].Id, thesis.Ref, Verdict.Supported, host.Time.GetUtcNow(), null, null, ClaimVerification.ByResolver("test-source", "test reference", null)), Ct);
        (QxId learningId, _) = await AgentReadTests.AdoptedLearningAsync(host);
        Learning learning = (await host.Learnings.GetAsync(learningId, Ct))!;
        ResolutionTally agent = await host.TrackRecords.GetAgentAsync(agentId, Ct);
        LearningEvidenceTally? evidence = await host.LearningEvidence.GetTallyAsync(learningId, learning.Context.Hash, DateTimeOffset.MaxValue, Ct);
        await host.Maintenance.SetPublishingPausedAsync(true, Ct);

        // Act
        int thesisPages = host.Theses.IdPageReads;
        JobRun first = (await host.SendAsync(new RebuildAggregates())).Value;
        int thesisPagesInFirst = host.Theses.IdPageReads - thesisPages;
        List<JobRun> runs = [first];
        while (!runs[^1].Finished && runs.Count < 200)
        {
            runs.Add((await host.SendAsync(new RebuildAggregates())).Value);
        }

        // Assert
        first.Finished.ShouldBeFalse();
        first.Processed.ShouldBe(0);
        thesisPagesInFirst.ShouldBe(0, "the theses phase waits until the clearing has ended");
        runs[^1].Finished.ShouldBeTrue();
        (await host.TrackRecords.GetAgentAsync(agentId, Ct)).ShouldBe(agent);
        (await host.LearningEvidence.GetTallyAsync(learningId, learning.Context.Hash, DateTimeOffset.MaxValue, Ct)).ShouldBe(evidence);
    }

    [Fact]
    public async Task GivenAnotherExecutionHoldsTheRebuildLease_WhenTheRebuildRuns_ThenItIsRefusedUntilTheLeaseExpiresAndReleasesItsOwnAtTheEnd()
    {
        // Arrange
        using TestHost host = CatalogHost();
        (QxId agentId, Thesis thesis) = await PublishAsync(host);
        await host.RecordResolutionAsync(new ClaimResolution(thesis.Claims[0].Id, thesis.Ref, Verdict.Supported, host.Time.GetUtcNow(), null, null, ClaimVerification.ByResolver("test-source", "test reference", null)), Ct);
        ResolutionTally incremental = await host.TrackRecords.GetAgentAsync(agentId, Ct);
        await host.Maintenance.SetPublishingPausedAsync(true, Ct);
        (await host.Maintenance.TryHoldRebuildLeaseAsync("other", host.Time.GetUtcNow(), RebuildLimits.Default.LeaseDuration, Ct)).ShouldBeTrue();

        // Act
        QxResult<JobRun> whileHeld = await host.SendAsync(new RebuildAggregates());
        ResolutionTally untouched = await host.TrackRecords.GetAgentAsync(agentId, Ct);
        Versioned<string?>? position = await host.Checkpoints.GetAsync(RebuildAggregatesHandler.Job, Ct);
        host.Time.Advance(RebuildLimits.Default.LeaseDuration + TimeSpan.FromSeconds(1));
        QxResult<JobRun> afterExpiry = await host.SendAsync(new RebuildAggregates());
        bool freeAfterwards = await host.Maintenance.TryHoldRebuildLeaseAsync("next", host.Time.GetUtcNow(), RebuildLimits.Default.LeaseDuration, Ct);

        // Assert
        whileHeld.Error.ShouldBe(RebuildAggregatesHandler.Running);
        untouched.ShouldBe(incremental, "a refused execution changes nothing");
        position.ShouldBeNull("nor saves a position");
        afterExpiry.IsSuccess.ShouldBeTrue(afterExpiry.Error?.ToString());
        afterExpiry.Value.Finished.ShouldBeTrue();
        freeAfterwards.ShouldBeTrue("an execution releases its lease when it ends");
        (await host.TrackRecords.GetAgentAsync(agentId, Ct)).ShouldBe(incremental);
    }

    [Fact]
    public async Task GivenAnExecutionWhoseLeaseIsTakenOverWhileItRuns_WhenItReachesItsNextPage_ThenItStopsWithoutSavingAndLeavesTheLeaseToTheOther()
    {
        // Arrange: the lease expires and another execution takes it while this one works on a learning, before it
        // refreshes the learning's second context, whose saved state is gone.
        using TestHost host = CatalogHost();
        (QxId learningId, _) = await AgentReadTests.AdoptedLearningAsync(host);
        Learning learning = (await host.Learnings.GetAsync(learningId, Ct))!;
        Context weeks = learning.Context.With(ContextDimension.Horizon, "weeks");
        Retrospective against = host.Content.Retrospectives.First() with { Id = TestHost.NewId(), OwnerId = TestHost.NewId(), Context = weeks, PublishedAt = host.Time.GetUtcNow() };
        await host.Content.PublishRetrospectiveAsync(against, ContentHash.Of("{}"u8), Ct);
        await host.LinkEvidenceAsync(learningId, against, EdgeType.ContradictedBy, Ct);
        host.Learnings.ForgetState(learningId, weeks.Hash);
        await host.Maintenance.SetPublishingPausedAsync(true, Ct);
        host.Learnings.BeforeNextGetState = async () =>
        {
            host.Time.Advance(RebuildLimits.Default.LeaseDuration + TimeSpan.FromSeconds(1));
            (await host.Maintenance.TryHoldRebuildLeaseAsync("other", host.Time.GetUtcNow(), RebuildLimits.Default.LeaseDuration, Ct)).ShouldBeTrue();
        };

        // Act
        QxResult<JobRun> run = await host.SendAsync(new RebuildAggregates());
        string? saved = (await host.Checkpoints.GetAsync(RebuildAggregatesHandler.Job, Ct))?.Value;

        // Assert
        run.Error.ShouldBe(RebuildAggregatesHandler.Running);
        host.Learnings.States.ShouldNotContain(s => s.LearningId == learningId && s.Context.Hash == weeks.Hash, "it writes nothing once the lease is gone");
        saved.ShouldNotBeNull().ShouldContain("\"learnings\"", Case.Sensitive, "the position saved before the takeover stands");
        (await host.Maintenance.TryHoldRebuildLeaseAsync("third", host.Time.GetUtcNow(), RebuildLimits.Default.LeaseDuration, Ct)).ShouldBeFalse("the other execution still holds it");
    }

    [Fact]
    public async Task GivenAContextLookupThatMeetsManyEmptyPages_WhenTheRebuildRunsWithASmallPageBound_ThenEachRunStopsInsideTheLookupAndTheNextResumesIt()
    {
        // Arrange: a learning with evidence in a second context whose saved state is gone, so the rebuild finds that
        // context from its first counted row, behind more empty pages than one run may read.
        TestHost? created = null;
        EmptyCountedPagesEvidenceStore evidence = new(() => created!.LearningEvidence);
        using TestHost host = created = new(b =>
        {
            b.RegisterInstance(Catalog);
            b.RegisterInstance(new RebuildLimits(RebuildAggregatesHandler.MaxItemsPerRun, MaxPages: 10, ClearPageSize: 1_000));
            b.RegisterInstance(evidence).As<ILearningEvidenceStore>();
        });
        (QxId learningId, _) = await AgentReadTests.AdoptedLearningAsync(host);
        Learning learning = (await host.Learnings.GetAsync(learningId, Ct))!;
        Context weeks = learning.Context.With(ContextDimension.Horizon, "weeks");
        Retrospective against = host.Content.Retrospectives.First() with { Id = TestHost.NewId(), OwnerId = TestHost.NewId(), Context = weeks, PublishedAt = host.Time.GetUtcNow() };
        await host.Content.PublishRetrospectiveAsync(against, ContentHash.Of("{}"u8), Ct);
        await host.LinkEvidenceAsync(learningId, against, EdgeType.ContradictedBy, Ct);
        LearningContextState incremental = host.Learnings.States.Single(s => s.LearningId == learningId && s.Context.Hash == weeks.Hash);
        host.Learnings.ForgetState(learningId, weeks.Hash);
        evidence.EmptyContext = weeks.Hash;
        evidence.EmptyPages = 25;
        await host.Maintenance.SetPublishingPausedAsync(true, Ct);

        // Act
        List<JobRun> runs = [];
        do
        {
            QxResult<JobRun> run = await host.SendAsync(new RebuildAggregates());
            run.IsSuccess.ShouldBeTrue(run.Error?.ToString());
            runs.Add(run.Value);
        }
        while (!runs[^1].Finished && runs.Count < 30);

        // Assert: 25 empty pages and the last supporting page, each read once across the runs, then the contradicting
        // row that names the context.
        runs[^1].Finished.ShouldBeTrue();
        runs.Count.ShouldBeGreaterThan(3, "no run reads more than its page bound");
        evidence.CountedReads.ShouldBe(26, "a resumed lookup continues from its saved token");
        host.Learnings.States.Single(s => s.LearningId == learningId && s.Context.Hash == weeks.Hash).Status.ShouldBe(incremental.Status);
        host.Learnings.States.Single(s => s.LearningId == learningId && s.Context.Hash == weeks.Hash).ContradictingCount.ShouldBe(incremental.ContradictingCount);
    }

    [Fact]
    public async Task GivenAnItemFailsInAnExecutionThatStopsAtItsBudget_WhenALaterExecutionFinishes_ThenTheFinishingLineCountsThatFailure()
    {
        // Arrange: two learnings, the first state read of the rebuild fails, and an item budget so small that the
        // execution that meets the failure stops before the other learning is rebuilt.
        CapturingLogger<RebuildAggregatesHandler> logger = new();
        using TestHost host = new(b =>
        {
            b.RegisterInstance(Catalog);
            b.RegisterInstance(new RebuildLimits(MaxItems: 1, MaxPages: RebuildAggregatesHandler.MaxPagesPerRun, ClearPageSize: 1_000));
            b.RegisterInstance(logger).As<ILogger<RebuildAggregatesHandler>>();
        });
        await AgentReadTests.AdoptedLearningAsync(host);
        await AgentReadTests.AdoptedLearningAsync(host);
        await host.Maintenance.SetPublishingPausedAsync(true, Ct);
        int failedInRun = -1;
        List<JobRun> runs = [];
        host.Learnings.BeforeNextGetState = () =>
        {
            failedInRun = runs.Count;
            throw new InvalidOperationException("The learning's state could not be read.");
        };

        // Act
        do
        {
            QxResult<JobRun> run = await host.SendAsync(new RebuildAggregates());
            run.IsSuccess.ShouldBeTrue(run.Error?.ToString());
            runs.Add(run.Value);
        }
        while (!runs[^1].Finished && runs.Count < 50);

        // Assert
        runs[^1].Finished.ShouldBeTrue();
        failedInRun.ShouldBeGreaterThanOrEqualTo(0);
        failedInRun.ShouldBeLessThan(runs.Count - 1, "the failure was met by an execution before the one that finished");
        logger.Entries.ShouldContain(e => e.EventId.Id == 3024);
        logger.Entries.Single(e => e.EventId.Id == 3037).Message.ShouldContain(", 1 not settled");
    }

    [Fact]
    public async Task GivenAFinishedRebuildThatCountedAFailure_WhenANewRebuildRuns_ThenItsFinishingLineStartsCountingAgain()
    {
        // Arrange
        CapturingLogger<RebuildAggregatesHandler> logger = new();
        using TestHost host = new(b =>
        {
            b.RegisterInstance(Catalog);
            b.RegisterInstance(logger).As<ILogger<RebuildAggregatesHandler>>();
        });
        await AgentReadTests.AdoptedLearningAsync(host);
        await host.Maintenance.SetPublishingPausedAsync(true, Ct);
        host.Learnings.BeforeNextGetState = () => throw new InvalidOperationException("The learning's state could not be read.");
        (await host.SendAsync(new RebuildAggregates())).Value.Finished.ShouldBeTrue();

        // Act
        (await host.SendAsync(new RebuildAggregates())).Value.Finished.ShouldBeTrue();

        // Assert
        logger.Entries.Where(e => e.EventId.Id == 3037).Select(e => e.Message.Contains(", 1 not settled", StringComparison.Ordinal)).ShouldBe([true, false]);
    }

    [Theory]
    [InlineData("clear")]
    [InlineData("theses")]
    [InlineData("learnings")]
    public async Task GivenPublishingResumedInAPhaseOfTheRebuild_WhenItIsPausedAndRebuiltAgain_ThenTheRunStoppedThereAndTheTotalsAreRight(string phase)
    {
        // Arrange: a verdict and an adopted learning; publishing resumes as soon as the saved position is in the phase.
        TestHost? made = null;
        CapturingLogger<RebuildAggregatesHandler> logger = new();
        HookedMaintenanceStore maintenance = new(() => made!.Maintenance);
        using TestHost host = made = new(b =>
        {
            b.RegisterInstance(Catalog);
            b.RegisterInstance(maintenance).As<IMaintenanceStore>();
            b.RegisterInstance(logger).As<ILogger<RebuildAggregatesHandler>>();
        });
        (QxId agentId, Thesis thesis) = await PublishAsync(host);
        await SupportAsync(host, thesis);
        (QxId learningId, _) = await AgentReadTests.AdoptedLearningAsync(host);
        Learning learning = (await host.Learnings.GetAsync(learningId, Ct))!;
        ResolutionTally agent = await host.TrackRecords.GetAgentAsync(agentId, Ct);
        LearningEvidenceTally? evidence = await host.LearningEvidence.GetTallyAsync(learningId, learning.Context.Hash, DateTimeOffset.MaxValue, Ct);
        await host.Maintenance.SetPublishingPausedAsync(true, Ct);
        int holds = 0;
        int holdsWhenResumed = 0;
        maintenance.OnLease = () =>
        {
            holds++;
            string? saved = host.Checkpoints.GetAsync(RebuildAggregatesHandler.Job, Ct).GetAwaiter().GetResult()?.Value;
            if (holdsWhenResumed == 0 && saved?.Contains($"\"Phase\":\"{phase}\"", StringComparison.Ordinal) == true)
            {
                holdsWhenResumed = holds;
                host.Maintenance.SetPublishingPausedAsync(false, Ct).GetAwaiter().GetResult();
            }
        };

        // Act: while publishing is live a verdict is counted, and a racing write leaves a row that no source has.
        QxResult<JobRun> stopped = await host.SendAsync(new RebuildAggregates());
        int holdsUntilStopped = holds;
        string? position = (await host.Checkpoints.GetAsync(RebuildAggregatesHandler.Job, Ct))?.Value;
        QxResult<JobRun> live = await host.SendAsync(new RebuildAggregates());
        (QxId laterAgent, Thesis later) = await PublishAsync(host);
        await SupportAsync(host, later);
        await LeaveStrayCountAsync(host, agentId);
        await host.Maintenance.SetPublishingPausedAsync(true, Ct);
        await RunUntilFinishedAsync(host, new RebuildAggregates());

        // Assert
        stopped.Error.ShouldBe(RebuildAggregatesHandler.Resumed);
        logger.Entries.Single(e => e.EventId.Id == 3162).Message.ShouldContain("Pause publishing again");
        holdsUntilStopped.ShouldBe(holdsWhenResumed, "it stops at the check that finds publishing resumed");
        position.ShouldNotBeNull().ShouldContain($"\"{phase}\"", Case.Sensitive, "the position stays, so the leaderboards wait");
        live.Error.ShouldBe(RebuildAggregatesHandler.NotPaused);
        (await host.TrackRecords.GetAgentAsync(agentId, Ct)).ShouldBe(agent);
        (await host.TrackRecords.GetAgentAsync(laterAgent, Ct)).Decided.ShouldBe(1);
        (await host.TrackRecords.GetInstrumentAsync(TestHost.Ko, Ct)).Decided.ShouldBe(2);
        (await host.LearningEvidence.GetTallyAsync(learningId, learning.Context.Hash, DateTimeOffset.MaxValue, Ct)).ShouldBe(evidence);
    }

    [Fact]
    public async Task GivenPublishingResumedAndPausedAgainBetweenTwoRuns_WhenTheRebuildGoesOn_ThenItStartsOver()
    {
        // Arrange: one unit of item work a run, so the first run stops among the theses.
        CapturingLogger<RebuildAggregatesHandler> logger = new();
        using TestHost host = new(b =>
        {
            b.RegisterInstance(Catalog);
            b.RegisterInstance(new RebuildLimits(MaxItems: 1, MaxPages: RebuildAggregatesHandler.MaxPagesPerRun, ClearPageSize: 1_000));
            b.RegisterInstance(logger).As<ILogger<RebuildAggregatesHandler>>();
        });
        (QxId agentId, Thesis thesis) = await PublishAsync(host);
        await SupportAsync(host, thesis);
        await PublishAsync(host);
        ResolutionTally agent = await host.TrackRecords.GetAgentAsync(agentId, Ct);
        await host.Maintenance.SetPublishingPausedAsync(true, Ct);
        JobRun first = (await host.SendAsync(new RebuildAggregates())).Value;

        // Act
        await host.Maintenance.SetPublishingPausedAsync(false, Ct);
        await LeaveStrayCountAsync(host, agentId);
        await host.Maintenance.SetPublishingPausedAsync(true, Ct);
        await RunUntilFinishedAsync(host, new RebuildAggregates());

        // Assert
        first.Finished.ShouldBeFalse();
        logger.Entries.Count(e => e.EventId.Id == 3161).ShouldBe(1, "later runs of the same pause go on where the last stopped");
        (await host.TrackRecords.GetAgentAsync(agentId, Ct)).ShouldBe(agent);
    }

    [Fact]
    public async Task GivenPublishingResumedRightAfterAnyOneCheckOfTheRebuild_WhenItGoesOn_ThenItCountsAtMostOneMoreUnitAndStopsAtTheNextCheck()
    {
        // Arrange and act: a rebuild of two theses on one page, one with two verdicts, and a learning with several links, for each check in turn.
        int resumedAfter = 0;
        bool stopped = true;
        List<int> counted = [];
        while (stopped)
        {
            resumedAfter++;
            resumedAfter.ShouldBeLessThan(200);
            TestHost? made = null;
            HookedMaintenanceStore maintenance = new(() => made!.Maintenance);
            using TestHost host = made = new(b =>
            {
                b.RegisterInstance(Catalog);
                b.RegisterInstance(maintenance).As<IMaintenanceStore>();
            });
            DateOnly by = host.Today.AddDays(10);
            (QxId first, _) = await host.SeedAgentAsync();
            Thesis two = await PublishByAsync(host, first, ThesisAction.Buy, TestHost.MetricClaim(by), TestHost.MetricClaim(by));
            (QxId second, Thesis one) = await PublishAsync(host);
            await SupportAsync(host, two);
            await SupportAsync(host, two, 1);
            await SupportAsync(host, one);
            (QxId learningId, _) = await AgentReadTests.AdoptedLearningAsync(host);
            Learning learning = (await host.Learnings.GetAsync(learningId, Ct))!;
            for (string? token = null; (token = (await host.Maintenance.ClearAggregatesAsync(100, token, Ct)).ContinuationToken) is not null;)
            {
            }

            await host.Maintenance.SetPublishingPausedAsync(true, Ct);
            int checks = 0;
            int atResume = 0;
            maintenance.AfterPauseRead = async () =>
            {
                if (++checks == resumedAfter)
                {
                    atResume = await CountedAsync();
                    await host.Maintenance.SetPublishingPausedAsync(false, Ct);
                }
            };
            QxResult<JobRun> run = await host.SendAsync(new RebuildAggregates());

            // Assert
            stopped = !run.IsSuccess;
            int added = await CountedAsync() - atResume;
            if (stopped)
            {
                run.Error.ShouldBe(RebuildAggregatesHandler.Resumed);
                checks.ShouldBe(resumedAfter + 1);
                added.ShouldBeInRange(0, 1, $"resumed after check {resumedAfter}");
                counted.Add(added);
            }

            async Task<int> CountedAsync() =>
                (await host.TrackRecords.GetAgentAsync(first, Ct)).Decided
                + (await host.TrackRecords.GetAgentAsync(second, Ct)).Decided
                + ((await host.LearningEvidence.GetTallyAsync(learningId, learning.Context.Hash, DateTimeOffset.MaxValue, Ct))?.Supporting ?? 0);
        }

        counted.Sum().ShouldBeGreaterThan(4, "three verdicts and at least two links were each counted right after a check");
    }

    [Fact]
    public async Task GivenAThesisLeftBetweenItsVerdictAndItsAttesters_WhenPublishingResumesAsTheNextRunReadsIt_ThenItsVerdictIsNotCountedAgain()
    {
        // Arrange: the first run counts the verdict and stops there; its count is then lost, so counting it again would show.
        TestHost? made = null;
        HookedMaintenanceStore maintenance = new(() => made!.Maintenance);
        using TestHost host = made = new(b =>
        {
            b.RegisterInstance(Catalog);
            b.RegisterInstance(new RebuildLimits(MaxItems: 1, MaxPages: RebuildAggregatesHandler.MaxPagesPerRun, ClearPageSize: 1_000));
            b.RegisterInstance(maintenance).As<IMaintenanceStore>();
        });
        (QxId agentId, Thesis thesis) = await PublishAsync(host);
        await SupportAsync(host, thesis);
        await host.Maintenance.SetPublishingPausedAsync(true, Ct);
        JobRun first = (await host.SendAsync(new RebuildAggregates())).Value;
        int countedFirst = (await host.TrackRecords.GetAgentAsync(agentId, Ct)).Decided;
        string? position = (await host.Checkpoints.GetAsync(RebuildAggregatesHandler.Job, Ct))?.Value;
        for (string? token = null; (token = (await host.Maintenance.ClearAggregatesAsync(100, token, Ct)).ContinuationToken) is not null;)
        {
        }

        // Act: resumed right after the check before the outer page is read.
        int checks = 0;
        maintenance.AfterPauseRead = () => ++checks == 2 ? host.Maintenance.SetPublishingPausedAsync(false, Ct) : Task.CompletedTask;
        QxResult<JobRun> next = await host.SendAsync(new RebuildAggregates());

        // Assert
        (first.Finished, countedFirst).ShouldBe((false, 1));
        position.ShouldNotBeNull().ShouldContain("\"Step\":1", Case.Sensitive);
        next.Error.ShouldBe(RebuildAggregatesHandler.Resumed);
        (await host.TrackRecords.GetAgentAsync(agentId, Ct)).Decided.ShouldBe(0);
    }

    private static Task<bool> SupportAsync(TestHost host, Thesis thesis, int claim = 0) =>
        host.RecordResolutionAsync(new ClaimResolution(thesis.Claims[claim].Id, thesis.Ref, Verdict.Supported, host.Time.GetUtcNow(), null, null, ClaimVerification.ByResolver("test-source", "test reference", null)), Ct);

    // A count whose claim is stored nowhere: only a rebuild that clears again removes it.
    private static Task<bool> LeaveStrayCountAsync(TestHost host, QxId agentId) =>
        host.TrackRecords.ApplyToAgentAsync(agentId, new VersionRef(TestHost.NewId(), 1), TestHost.NewId(), ClaimContribution.Full(Verdict.Rejected, new Probability(7_000)), Ct);

    private static TestHost CatalogHost() => new(b => b.RegisterInstance(Catalog));

    private static async Task<(QxId AgentId, Thesis Thesis)> PublishAsync(TestHost host)
    {
        (QxId agentId, _) = await host.SeedAgentAsync();
        return (agentId, await PublishByAsync(host, agentId, ThesisAction.Buy));
    }

    private static async Task<Thesis> PublishByAsync(TestHost host, QxId agentId, ThesisAction action, params ClaimInput[] claims)
    {
        QxId ownerId = (await host.Agents.GetAsync(agentId, Ct))!.Value.OwnerId!.Value;
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        QxResult<WriteReceipt> receipt = await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy, claims) with { Action = action }));
        receipt.IsSuccess.ShouldBeTrue(receipt.Error?.ToString());
        return (await host.Theses.GetAsync(receipt.Value.Node.Id, 1, Ct))!;
    }

    private static async Task RunUntilFinishedAsync(TestHost host, Medino.IRequest<QxResult<JobRun>> job)
    {
        for (int run = 0; run < 10; run++)
        {
            QxResult<JobRun> result = await host.SendAsync(job);
            result.IsSuccess.ShouldBeTrue(result.Error?.ToString());
            if (result.Value.Finished)
            {
                return;
            }
        }

        throw new InvalidOperationException("The rebuild did not finish.");
    }

    // Every aggregate the arrangement touches, as one comparable string.
    private static async Task<string> SnapshotAsync(TestHost host, QxId[] agents, QxId owner, Learning learning, Context other)
    {
        List<string> parts = [];
        foreach (QxId agent in agents)
        {
            parts.Add($"agent {agent}: {Describe(await host.TrackRecords.GetAgentAsync(agent, Ct))}");
        }

        parts.Add($"instrument: {Describe(await host.TrackRecords.GetInstrumentAsync(TestHost.Ko, Ct))}");
        parts.Add($"owner: {await host.Directions.GetOwnerAsync(TestHost.Ko, owner, Ct)}");
        foreach (Context context in new[] { learning.Context, other })
        {
            parts.Add($"tally {context.Hash}: {await host.LearningEvidence.GetTallyAsync(learning.Id, context.Hash, DateTimeOffset.MaxValue, Ct)}");
            LearningContextState? state = host.Learnings.States.SingleOrDefault(s => s.LearningId == learning.Id && s.Context.Hash == context.Hash);
            parts.Add($"state {context.Hash}: {state?.Status} {state?.SupportingCount} {state?.ContradictingCount}");
        }

        return string.Join(Environment.NewLine, parts);
    }

    private static string Describe(ResolutionTally tally) =>
        $"{tally.Supported}/{tally.Rejected}/{tally.Inconclusive} [{string.Join(", ", tally.Bins)}]";
}
