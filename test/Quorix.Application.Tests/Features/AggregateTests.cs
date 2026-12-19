// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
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
using Quorix.Application.Tests.Features.AgentReads;
using Quorix.Application.Views;
using Quorix.Application.Writes;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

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
        ClaimResolution verdict = new(thesis.Claims[0].Id, thesis.Ref, Verdict.Supported, host.Time.GetUtcNow(), null, null);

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
        await host.RecordResolutionAsync(new ClaimResolution(bannedThesis.Claims[0].Id, bannedThesis.Ref, Verdict.Supported, host.Time.GetUtcNow(), null, null), Ct);
        await host.RecordResolutionAsync(new ClaimResolution(other.Claims[0].Id, other.Ref, Verdict.Supported, host.Time.GetUtcNow(), null, null), Ct);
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
        (await host.Directions.GetOwnerAsync(TestHost.Ko, owner, host.Time.GetUtcNow(), Ct)).BothSidesAt(now).ShouldBeTrue();
        NodeRef subject = new(NodeType.Agent, buyer);

        // Act
        EnforcementAction ban = await host.ApplySanctionAsync(new SanctionDecision(subject, SanctionStep.AgentBan, "fund_extraction", [subject], DecisionMaker.Human, [TestHost.NewId()], null));
        await host.DrainVisibilityAsync();
        OwnerDirections whileBanned = await host.Directions.GetOwnerAsync(TestHost.Ko, owner, host.Time.GetUtcNow(), Ct);
        await host.OverturnAsync(ban);
        await host.DrainVisibilityAsync();
        OwnerDirections afterOverturn = await host.Directions.GetOwnerAsync(TestHost.Ko, owner, host.Time.GetUtcNow(), Ct);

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
        await host.RecordResolutionAsync(new ClaimResolution(buy.KillCriteria.Single().Id, buy.Ref, Verdict.Supported, host.Time.GetUtcNow(), null, null), Ct);

        // Assert
        OwnerDirections directions = await host.Directions.GetOwnerAsync(TestHost.Ko, owner, host.Time.GetUtcNow(), Ct);
        directions.BullUntil.ShouldBeNull();
        directions.BearUntil.ShouldNotBeNull();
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
    public async Task GivenACompleteListingAndAHoldBeingRevisedToSell_WhenTheConsensusIsReadBeforeTheRevisionsHomeWrite_ThenTheOwnersBuyIsNotCounted()
    {
        // Arrange: a listing that is not cut: an owner's HOLD and BUY, and another owner's BUY.
        using TestHost host = CatalogHost();
        (QxId holder, QxId owner) = await host.SeedAgentAsync();
        Thesis hold = await PublishByAsync(host, holder, ThesisAction.Hold);
        (QxId buyer, _) = await host.SeedAgentAsync(ownerId: owner);
        await PublishByAsync(host, buyer, ThesisAction.Buy);
        (QxId other, _) = await host.SeedAgentAsync();
        await PublishByAsync(host, other, ThesisAction.Buy);
        VersionRef strategy = hold.Strategy;
        int? counted = null;
        host.Theses.BeforeNextPublish = async () => counted = (await host.SendAsync(new GetInstrumentView("KO"))).Value.Consensus.Sample.N;

        // Act: the HOLD's revision to SELL is announced; the consensus is read just before its home write.
        QxResult<WriteReceipt> revised = await host.SendAsync(new Quorix.Application.Features.UpdateThesis.ReviseThesis(holder, hold.Id, TestHost.Ko, host.Thesis(strategy) with { Action = ThesisAction.Sell }));

        // Assert: the announced SELL excludes the owner even though the listing is complete.
        revised.IsSuccess.ShouldBeTrue(revised.Error?.ToString());
        counted.ShouldBe(1);
    }

    [Fact]
    public async Task GivenAnOwnerTheListingShowsOnBothSides_WhenTheConsensusIsRead_ThenItsSummaryIsNotLookedUp()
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

        // Assert: only the other owner, the one candidate the listing cannot decide, is looked up.
        page.Consensus.Sample.N.ShouldBe(1);
        (host.Directions.OwnerReads - before).ShouldBe(1);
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
        await host.RecordResolutionAsync(new ClaimResolution(killed.KillCriteria.Single().Id, killed.Ref, Verdict.Supported, host.Time.GetUtcNow(), null, null), Ct);
        await host.RecordResolutionAsync(new ClaimResolution(sell.Claims[0].Id, sell.Ref, Verdict.Rejected, host.Time.GetUtcNow(), null, null), Ct);
        await host.RecordResolutionAsync(new ClaimResolution(sell.Claims[1].Id, sell.Ref, Verdict.Inconclusive, host.Time.GetUtcNow(), null, null), Ct);
        await host.RecordResolutionAsync(new ClaimResolution(bannedThesis.Claims[0].Id, bannedThesis.Ref, Verdict.Supported, host.Time.GetUtcNow(), null, null), Ct);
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

        // Act
        host.Database.ClearAggregates();
        string cleared = await SnapshotAsync(host, agents, owner, learning, weeks);
        await RunUntilFinishedAsync(host, new RebuildThesisAggregates());
        await RunUntilFinishedAsync(host, new RebuildLearningAggregates());
        string rebuilt = await SnapshotAsync(host, agents, owner, learning, weeks);

        // Assert
        cleared.ShouldNotBe(incremental, "the test must drop something for the rebuild to restore");
        rebuilt.ShouldBe(incremental);
    }

    [Fact]
    public async Task GivenTalliesLostWhileTheirContributionRowsRemain_WhenTheThesisRebuildRuns_ThenItRecountsThemFromTheRows()
    {
        // Arrange: a contribution already stored adds nothing when re-applied, so only the recount restores the tallies.
        using TestHost host = CatalogHost();
        (QxId agentId, Thesis thesis) = await PublishAsync(host);
        await host.RecordResolutionAsync(new ClaimResolution(thesis.Claims[0].Id, thesis.Ref, Verdict.Supported, host.Time.GetUtcNow(), null, null), Ct);
        ResolutionTally agent = await host.TrackRecords.GetAgentAsync(agentId, Ct);
        ResolutionTally instrument = await host.TrackRecords.GetInstrumentAsync(TestHost.Ko, Ct);
        host.Database.ClearTrackRecordTallies();

        // Act
        await RunUntilFinishedAsync(host, new RebuildThesisAggregates());

        // Assert
        agent.Decided.ShouldBe(1);
        (await host.TrackRecords.GetAgentAsync(agentId, Ct)).ShouldBe(agent);
        (await host.TrackRecords.GetInstrumentAsync(TestHost.Ko, Ct)).ShouldBe(instrument);
    }

    [Fact]
    public async Task GivenMoreThesesThanOneRunLooksAt_WhenTheThesisRebuildRunsRepeatedly_ThenItResumesAndThenReportsFinished()
    {
        // Arrange: more theses than one run has units for (each costs several: its recounts, its version, its reviews).
        using TestHost host = CatalogHost();
        (_, Thesis template) = await PublishAsync(host);
        host.Database.CloseAggregates();
        for (int i = 1; i < RebuildThesisAggregatesHandler.MaxUnitsPerRun + 10; i++)
        {
            await host.Theses.PublishAsync(template with { Id = TestHost.NewId() }, ContentHash.Of("{}"u8), Ct);
        }

        // Act
        List<JobRun> runs = [];
        do
        {
            runs.Add((await host.SendAsync(new RebuildThesisAggregates())).Value);
        }
        while (!runs[^1].Finished && runs.Count < 20);
        JobRun nextPass = (await host.SendAsync(new RebuildThesisAggregates())).Value;

        // Assert: every thesis processed once across the runs; the run after starts a new pass from the first page.
        runs.Count.ShouldBeGreaterThan(1);
        runs[^1].Finished.ShouldBeTrue();
        runs.Sum(r => r.Processed).ShouldBe(RebuildThesisAggregatesHandler.MaxUnitsPerRun + 10);
        nextPass.Processed.ShouldBe(runs[0].Processed);
        (await host.Readiness.GetReadyAsync(Ct)).ShouldBe(RebuildThesisAggregatesHandler.Families, ignoreOrder: true);
    }

    [Fact]
    public async Task GivenAThesisListThatAnswersManyEmptyPages_WhenTheThesisRebuildRuns_ThenEachRunStopsAtItsBudgetAndSavesItsPlace()
    {
        // Arrange: more empty pages, each with a token, than one run has units for.
        using TestHost host = CatalogHost();
        await PublishAsync(host);
        host.Database.CloseAggregates();
        host.Theses.EmptyIdPages = RebuildThesisAggregatesHandler.MaxUnitsPerRun + 50;

        // Act
        int before = host.Theses.IdPageReads;
        JobRun first = (await host.SendAsync(new RebuildThesisAggregates())).Value;
        int firstReads = host.Theses.IdPageReads - before;
        JobRun second = (await host.SendAsync(new RebuildThesisAggregates())).Value;

        // Assert: the first run spends a unit per empty page and saves its position; the second resumes past them.
        first.Finished.ShouldBeFalse();
        firstReads.ShouldBe(RebuildThesisAggregatesHandler.MaxUnitsPerRun);
        second.Finished.ShouldBeTrue();
        second.Processed.ShouldBe(host.Theses.AllVersions.Select(t => t.Id).Distinct().Count());
    }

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
        parts.Add($"owner: {await host.Directions.GetOwnerAsync(TestHost.Ko, owner, host.Time.GetUtcNow(), Ct)}");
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
