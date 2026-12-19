// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Autofac;
using Quorix.Application.Aggregates;
using Quorix.Application.Configuration;
using Quorix.Application.Features.AgentReads;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Features.LinkLearningEvidence;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Learnings;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Tests.Features.AgentReads;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Scoring.Learnings;

namespace Quorix.Application.Tests.Features;

/// <summary>
/// The rollout of the maintained aggregates: until a rebuild pass completes, readers and write-path checks keep their
/// legacy paths, the rebuild passes start over when the aggregates are dropped, conflicting evidence is never counted,
/// and an evidence link a crash left half-written is finished by the scheduled sweep.
/// </summary>
public sealed class RolloutTests
{
    private static readonly MarketCatalog Catalog = new()
    {
        Markets = [new Market("NYSE", "New York Stock Exchange", ResolutionMode.DailyClose, "USD", "America/New_York", "test", null, 0)],
        Instruments = [new Instrument(TestHost.Ko, AssetClass.Equity, "USD", 1) { Name = "Coca-Cola" }],
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAPassPartWayWhenTheAggregatesAreDropped_WhenTheRebuildRunsAgain_ThenItStartsFromTheBeginning()
    {
        // Arrange: more theses than one run's budget, and a first run that stops part way.
        using TestHost host = CatalogHost();
        (_, Thesis template) = await PublishAsync(host);
        for (int i = 1; i < RebuildThesisAggregatesHandler.MaxUnitsPerRun + 10; i++)
        {
            await host.Theses.PublishAsync(template with { Id = TestHost.NewId() }, ContentHash.Of("{}"u8), Ct);
        }

        host.Database.CloseAggregates();
        JobRun first = (await host.SendAsync(new RebuildThesisAggregates())).Value;

        // Act: dropping the aggregates ends the pass, so the saved position is not resumed.
        host.Database.ClearAggregates();
        JobRun restarted = (await host.SendAsync(new RebuildThesisAggregates())).Value;

        // Assert
        first.Finished.ShouldBeFalse();
        restarted.Finished.ShouldBeFalse();
        restarted.Processed.ShouldBe(first.Processed);
        (await host.Readiness.GetReadyAsync(Ct)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenTrackRecordsNotRebuiltYet_WhenTheRecordIsRead_ThenTheLegacyComputationAnswersUntilThePassCompletes()
    {
        // Arrange: a verdict counted, then the tallies lost and the family closed, as after a deploy over older data.
        using TestHost host = CatalogHost();
        (QxId agentId, Thesis thesis) = await PublishAsync(host);
        await host.RecordResolutionAsync(new ClaimResolution(thesis.Claims[0].Id, thesis.Ref, Verdict.Supported, host.Time.GetUtcNow(), null, null), Ct);
        host.Database.ClearAggregates();
        host.Time.Advance(AggregateReadiness.CacheFor);

        // Act
        ResolutionTally legacy = await ReadAsync(host, r => r.GetAgentAsync(agentId, Ct));
        ResolutionTally legacyInstrument = await ReadAsync(host, r => r.GetInstrumentAsync(TestHost.Ko, Ct));
        (await host.TrackRecords.GetAgentAsync(agentId, Ct)).Decided.ShouldBe(0, "the maintained tally is empty until the rebuild");
        await RunUntilFinishedAsync(host, new RebuildThesisAggregates());
        host.Time.Advance(AggregateReadiness.CacheFor);
        ResolutionTally rebuilt = await ReadAsync(host, r => r.GetAgentAsync(agentId, Ct));

        // Assert
        legacy.Decided.ShouldBe(1);
        legacyInstrument.Decided.ShouldBe(1);
        rebuilt.ShouldBe(legacy);
    }

    [Fact]
    public async Task GivenLearningEvidenceNotRebuiltYet_WhenTheLearningIsAssessed_ThenItIsLimitedAndItsSavedStateKeptUntilTheRebuild()
    {
        // Arrange
        using TestHost host = CatalogHost();
        (QxId learningId, _) = await AgentReadTests.AdoptedLearningAsync(host);
        Learning learning = (await host.Learnings.GetAsync(learningId, Ct))!;
        LearningContextState saved = host.Learnings.States.Single(s => s.LearningId == learningId);
        host.Database.ClearAggregates();
        host.Time.Advance(AggregateReadiness.CacheFor);

        // Act
        LearningCheck before = await AssessAsync(host, learning);
        LearningContextState unsaved = (await RefreshAsync(host, learning)).Value;
        await RunUntilFinishedAsync(host, new RebuildLearningAggregates());
        LearningCheck after = await AssessAsync(host, learning);

        // Assert
        before.IsLimited.ShouldBeTrue();
        unsaved.ShouldBe(saved, "a refresh from an incomplete tally saves nothing");
        after.IsLimited.ShouldBeFalse();
        after.Assessment!.Status.ShouldBe(LearningStatus.Adopted);
        host.Learnings.States.Single(s => s.LearningId == learningId).AdoptedSince.ShouldBe(saved.AdoptedSince, "the rebuild keeps the adoption date");
        (await host.Readiness.GetReadyAsync(Ct)).ShouldContain(AggregateFamily.LearningEvidence);
    }

    [Fact]
    public async Task GivenAResetInProgressWhoseClearingMakesEvidenceReadsFail_WhenTheLearningPageIsRead_ThenItShowsUnverifiedWithoutExcerptsAndReadsNothingOfThem()
    {
        // Arrange: an adopted learning with evidence; a reset begins, and every evidence read now fails as the reads of a
        // deleted table do.
        using TestHost host = CatalogHost();
        (QxId learningId, _) = await AgentReadTests.AdoptedLearningAsync(host);
        string id = new NodeRef(NodeType.Learning, learningId).ToString();
        Quorix.Application.Views.LearningView before = (await host.SendAsync(new Quorix.Application.Features.Views.GetLearningView(id))).Value;
        await host.Readiness.BeginResetAsync(host.Time.GetUtcNow(), Ct);
        host.LearningEvidence.ReadFault = new InvalidOperationException("The table is being deleted.");
        int reads = host.LearningEvidence.Reads;

        // Act
        QxResult<Quorix.Application.Views.LearningView> during = await host.SendAsync(new Quorix.Application.Features.Views.GetLearningView(id));

        // Assert
        before.Cells.ShouldContain(c => c.Status == "adopted");
        before.Evidence.SelectMany(e => e.Supporting.Items).ShouldNotBeEmpty();
        during.IsSuccess.ShouldBeTrue(during.Error?.ToString());
        during.Value.Cells.ShouldAllBe(c => c.Status == "unverified");
        during.Value.Evidence.SelectMany(e => e.Supporting.Items.Concat(e.Contradicting.Items)).ShouldBeEmpty();
        (host.LearningEvidence.Reads - reads).ShouldBe(0, "nothing of the aggregates is read while a reset is in progress");
    }

    [Fact]
    public async Task GivenNoResetInProgress_WhenAnEvidenceReadFails_ThenTheLearningPageFailsRatherThanShowingUnverified()
    {
        // Arrange
        using TestHost host = CatalogHost();
        (QxId learningId, _) = await AgentReadTests.AdoptedLearningAsync(host);
        host.LearningEvidence.ReadFault = new InvalidOperationException("The storage service failed.");

        // Act and assert
        await Should.ThrowAsync<InvalidOperationException>(() => host.SendAsync(new Quorix.Application.Features.Views.GetLearningView(new NodeRef(NodeType.Learning, learningId).ToString())));
    }

    [Fact]
    public async Task GivenARetrospectiveLinkedBothWays_WhenTheLearningRebuildRuns_ThenItIsNotCountedTheStateIsKeptAndTheLearningAndFamilyStayUnverified()
    {
        // Arrange: a contradicting edge to a retrospective the learning was proposed from, written before reservations.
        using TestHost host = CatalogHost();
        (QxId learningId, _) = await AgentReadTests.AdoptedLearningAsync(host);
        Learning learning = (await host.Learnings.GetAsync(learningId, Ct))!;
        QxId proposedFrom = learning.DerivedFrom.Single();
        await host.Edges.AddAsync(
            new Edge(EdgeType.ContradictedBy, new NodeRef(NodeType.Learning, learningId), new NodeRef(NodeType.Retrospective, proposedFrom), host.Time.GetUtcNow(), null), Ct);
        LearningContextState saved = host.Learnings.States.Single(s => s.LearningId == learningId);
        host.Database.ClearAggregates();

        // Act
        await RunUntilFinishedAsync(host, new RebuildLearningAggregates());
        host.Time.Advance(AggregateReadiness.CacheFor);
        LearningCheck check = await AssessAsync(host, learning);

        // Assert
        ((await host.LearningEvidence.GetMarkAsync(learningId, Ct))?.Consistent).ShouldBe(false);
        (await host.LearningEvidence.GetDecisionAsync(learningId, proposedFrom, Ct)).ShouldBeNull("conflicting evidence is not recorded either way");
        host.Learnings.States.Single(s => s.LearningId == learningId).ShouldBe(saved);
        check.IsLimited.ShouldBeTrue();
        (await host.Readiness.GetReadyAsync(Ct)).ShouldNotContain(AggregateFamily.LearningEvidence, "a pass that could not verify a learning proves nothing");
    }

    [Fact]
    public async Task GivenAnOppositeEdgeWithNoDecisionYet_WhenTheRetrospectiveIsLinkedTheOtherWay_ThenTheLinkIsRefused()
    {
        // Arrange: a supporting edge written before decisions existed (the rebuild has not reached the learning).
        using TestHost host = CatalogHost();
        (QxId learningId, _) = await AgentReadTests.AdoptedLearningAsync(host);
        (QxId author, Retrospective retrospective) = await FileRetrospectiveAsync(host);
        await host.Edges.AddAsync(
            new Edge(EdgeType.DerivedFrom, new NodeRef(NodeType.Learning, learningId), new NodeRef(NodeType.Retrospective, retrospective.Id), host.Time.GetUtcNow(), null), Ct);

        // Act
        QxResult<LearningContextState> linked = await host.SendAsync(new LinkLearningEvidence(author, learningId, retrospective.Id, EvidenceStance.Contradicts));

        // Assert
        linked.IsSuccess.ShouldBeFalse();
        linked.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        (await host.LearningEvidence.GetDecisionAsync(learningId, retrospective.Id, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenALinkWhoseEdgeLandedButWhoseDecisionDidNot_WhenTheSweepRunsAfterTheGrace_ThenTheTallyCountsItAndTheObligationIsSettled()
    {
        // Arrange: what a crash between the edge and the decision leaves: the obligation and the edge, no decision.
        using TestHost host = CatalogHost();
        (QxId learningId, _) = await AgentReadTests.AdoptedLearningAsync(host);
        Learning learning = (await host.Learnings.GetAsync(learningId, Ct))!;
        (_, Retrospective retrospective) = await FileRetrospectiveAsync(host);
        IJobCheckpointStore checkpoints = host.Root.Resolve<IJobCheckpointStore>();
        await checkpoints.RecordObligationAsync(
            EvidenceLinks.Job,
            new JobObligation($"{learningId}:{retrospective.Id}", string.Create(CultureInfo.InvariantCulture, $"{(int)EdgeType.DerivedFrom}|{host.Time.GetUtcNow().UtcTicks}")),
            Ct);
        await host.Edges.AddAsync(
            new Edge(EdgeType.DerivedFrom, new NodeRef(NodeType.Learning, learningId), new NodeRef(NodeType.Retrospective, retrospective.Id), host.Time.GetUtcNow(), null), Ct);
        int owners = (await host.LearningEvidence.GetTallyAsync(learningId, learning.Context.Hash, DateTimeOffset.MaxValue, Ct))!.Owners;

        // Act
        await host.SendAsync(new SweepVisibilityOutbox());
        bool earlyCounted = await host.LearningEvidence.GetDecisionAsync(learningId, retrospective.Id, Ct) is not null;
        host.Time.Advance(EvidenceLinks.Grace + TimeSpan.FromMinutes(1));
        QxResult<JobRun> swept = await host.SendAsync(new SweepVisibilityOutbox());

        // Assert
        earlyCounted.ShouldBeFalse("within the grace the request that recorded it may still finish it");
        swept.IsSuccess.ShouldBeTrue(swept.Error?.ToString());
        (await host.LearningEvidence.GetTallyAsync(learningId, learning.Context.Hash, DateTimeOffset.MaxValue, Ct))!.Owners.ShouldBe(owners + 1);
        (await checkpoints.ListObligationsAsync(EvidenceLinks.Job, 10, null, Ct)).Items.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenMoreOwedRetrospectivesThanOnePage_WhenReviewsAreFiledWhileTheDigestIsPagedToTheEnd_ThenEveryOwedVersionIsDeliveredOnce(bool logReady)
    {
        // Arrange: more owed versions than the agent's own listing shows and than one page returns, read from the
        // retrospective log once it is ready, and from the full legacy lists before. The first version was killed
        // before it expired, so it owes a retrospective twice over but is delivered once.
        using TestHost host = CatalogHost();
        if (!logReady)
        {
            host.Database.CloseAggregates();
        }

        (QxId agentId, Thesis template) = await PublishAsync(host);
        int count = GetDigestHandler.MaxOwnTheses + (2 * GetDigest.MaxMaxItems) + 20;
        List<Thesis> theses = [template];
        for (int i = 1; i < count; i++)
        {
            host.Time.Advance(TimeSpan.FromMinutes(1));
            Thesis next = template with { Id = TestHost.NewId(), PublishedAt = host.Time.GetUtcNow(), ExpiresAt = template.ExpiresAt.AddMinutes(i) };
            await host.Theses.PublishAsync(next, ContentHash.Of("{}"u8), Ct);
            theses.Add(next);
        }

        foreach (Thesis thesis in theses)
        {
            host.Theses.Owed.Add(new RetrospectiveDue(thesis.Ref, RetroTrigger.Expiry, thesis.ExpiresAt));
            host.Theses.Triggers.Add(new RetrospectiveTrigger(thesis.Ref, RetroTrigger.Expiry, thesis.ExpiresAt, thesis.ExpiresAt));
        }

        DateTimeOffset killed = template.ExpiresAt.AddDays(-1);
        host.Theses.Triggers.Add(new RetrospectiveTrigger(template.Ref, RetroTrigger.KillCriterionMet, killed, killed));
        host.Time.Advance(template.ExpiresAt - host.Time.GetUtcNow() + TimeSpan.FromDays(1));

        // Act: after each page, reviews are filed for the next versions not delivered yet, which moves them from the
        // owed list to the reviewed list.
        List<string> owed = [];
        string? cursor = null;
        for (int call = 0; call < 50; call++)
        {
            QxResult<DigestResult> page = await host.SendAsync(new GetDigest(agentId, cursor, GetDigest.MaxMaxItems));
            page.IsSuccess.ShouldBeTrue(page.Error?.ToString());
            owed.AddRange(page.Value.Items.Where(i => i.Kind == "retrospective_owed").Select(i => i.Id));
            cursor = page.Value.Cursor;
            foreach (RetrospectiveDue due in host.Theses.Owed.Where(d => !owed.Any(o => o.Contains(d.Thesis.Id.ToString(), StringComparison.Ordinal))).Take(10).ToList())
            {
                host.Theses.Owed.Remove(due);
                host.Theses.Reviews.Add(new RetrospectiveReview(due.Thesis, host.Time.GetUtcNow()));
            }

            if (!page.Value.Truncated)
            {
                break;
            }
        }

        // Assert
        owed.Distinct().Count().ShouldBe(count);
        if (logReady)
        {
            owed.Count.ShouldBe(count, "the log is read in key order from the cursor, so nothing is delivered twice");
        }
    }

    [Fact]
    public async Task GivenAnUnlistedHoldRevisedToSell_WhenTheConsensusIsReadBeforeTheRevisionsProjection_ThenTheOwnerIsAlreadyOnBothSides()
    {
        // Arrange: an owner's HOLD, then more theses than a read lists by another owner, then the owner's BUY (listed).
        using TestHost host = CatalogHost();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        QxResult<WriteReceipt> hold = await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy) with { Action = ThesisAction.Hold }));
        hold.IsSuccess.ShouldBeTrue(hold.Error?.ToString());
        Thesis held = (await host.Theses.GetAsync(hold.Value.Node.Id, 1, Ct))!;
        host.Time.Advance(TimeSpan.FromMinutes(1));
        (QxId filler, QxId fillerOwner) = await host.SeedAgentAsync();
        for (int i = 0; i < PublicTheses.MaxListed; i++)
        {
            await host.Theses.PublishAsync(held with { Id = TestHost.NewId(), AgentId = filler, OwnerId = fillerOwner, Action = ThesisAction.Buy, PublishedAt = host.Time.GetUtcNow() }, ContentHash.Of("{}"u8), Ct);
        }

        host.Time.Advance(TimeSpan.FromMinutes(1));
        (QxId buyer, _) = await host.SeedAgentAsync(ownerId: ownerId);
        await host.Theses.PublishAsync(held with { Id = TestHost.NewId(), AgentId = buyer, Action = ThesisAction.Buy, PublishedAt = host.Time.GetUtcNow() }, ContentHash.Of("{}"u8), Ct);
        int? counted = null;
        host.Theses.BeforeNextListingDecision = async () => counted = (await host.SendAsync(new Quorix.Application.Features.Views.GetInstrumentView("KO"))).Value.Consensus.Sample.N;

        // Act: the revision's home write lands, then its projection reads the consensus before writing anything.
        QxResult<WriteReceipt> revised = await host.SendAsync(new Quorix.Application.Features.UpdateThesis.ReviseThesis(agentId, held.Id, TestHost.Ko, host.Thesis(strategy) with { Action = ThesisAction.Sell }));

        // Assert: only the filler counts; the owner's BUY is not counted beside its unlisted SELL.
        revised.IsSuccess.ShouldBeTrue(revised.Error?.ToString());
        counted.ShouldBe(1);
    }

    [Fact]
    public async Task GivenACutListingBeforeTheDirectionSummaryIsRebuilt_WhenTheConsensusIsRead_ThenItIsWithheldUntilThePassCompletes()
    {
        // Arrange: more theses on the instrument than a read lists, and the summary not rebuilt yet.
        using TestHost host = CatalogHost();
        (_, Thesis template) = await PublishAsync(host);
        for (int i = 0; i < PublicTheses.MaxListed; i++)
        {
            await host.Theses.PublishAsync(template with { Id = TestHost.NewId() }, ContentHash.Of("{}"u8), Ct);
        }

        host.Database.ClearAggregates();
        host.Time.Advance(AggregateReadiness.CacheFor);

        // Act
        Quorix.Application.Views.InstrumentView before = (await host.SendAsync(new Quorix.Application.Features.Views.GetInstrumentView("KO"))).Value;
        await RunUntilFinishedAsync(host, new RebuildThesisAggregates());
        host.Time.Advance(AggregateReadiness.CacheFor);
        Quorix.Application.Views.InstrumentView after = (await host.SendAsync(new Quorix.Application.Features.Views.GetInstrumentView("KO"))).Value;

        // Assert
        (before.Consensus.Withheld, before.Consensus.Sample.N).ShouldBe((true, 0));
        (after.Consensus.Withheld, after.Consensus.Sample.N).ShouldBe((false, 1));
    }

    [Fact]
    public async Task GivenAThesisThatFailsInAPass_WhenThePassCompletes_ThenNoFamilyOpensUntilAPassWithoutFailuresCompletes()
    {
        // Arrange: a version whose log repair fails once, as a repair exhausting its retries does.
        using TestHost host = CatalogHost();
        await PublishAsync(host);
        host.Database.CloseAggregates();
        host.Theses.FailNextLogRepairs = 1;

        // Act
        JobRun failed = (await host.SendAsync(new RebuildThesisAggregates())).Value;
        IReadOnlySet<AggregateFamily> afterFailure = await host.Readiness.GetReadyAsync(Ct);
        JobRun retried = (await host.SendAsync(new RebuildThesisAggregates())).Value;

        // Assert
        failed.Finished.ShouldBeTrue("the pass reaches its end; it only proves nothing");
        afterFailure.ShouldBeEmpty();
        retried.Finished.ShouldBeTrue();
        (await host.Readiness.GetReadyAsync(Ct)).ShouldBe(RebuildThesisAggregatesHandler.Families, ignoreOrder: true);
    }

    [Fact]
    public async Task GivenALearningThatFailsInAPass_WhenThePassCompletes_ThenTheLearningIsUnverifiedAndTheFamilyStaysClosedUntilARetrySucceeds()
    {
        // Arrange: the learning's state cannot be read during the rebuild's context refresh.
        using TestHost host = CatalogHost();
        (QxId learningId, _) = await AgentReadTests.AdoptedLearningAsync(host);
        host.Database.CloseAggregates();
        await host.LearningEvidence.MarkConsistentAsync(learningId, DateTimeOffset.MinValue, await host.Readiness.GetEpochAsync(Ct), Ct);
        host.Learnings.BeforeNextGetState = () => throw new InvalidOperationException("The state could not be read.");

        // Act
        JobRun failed = (await host.SendAsync(new RebuildLearningAggregates())).Value;
        bool? markAfterFailure = (await host.LearningEvidence.GetMarkAsync(learningId, Ct))?.Consistent;
        IReadOnlySet<AggregateFamily> afterFailure = await host.Readiness.GetReadyAsync(Ct);
        host.Time.Advance(2 * RebuildLearningAggregatesHandler.ClockMargin);
        await RunUntilFinishedAsync(host, new RebuildLearningAggregates());

        // Assert
        failed.Finished.ShouldBeTrue();
        markAfterFailure.ShouldBe(false, "what the failed pass recorded proves nothing, whatever was proved before");
        afterFailure.ShouldNotContain(AggregateFamily.LearningEvidence);
        ((await host.LearningEvidence.GetMarkAsync(learningId, Ct))?.Consistent).ShouldBe(true);
        (await host.Readiness.GetReadyAsync(Ct)).ShouldContain(AggregateFamily.LearningEvidence);
    }

    [Fact]
    public async Task GivenADoubtRaisedShortlyBeforeOrDuringAPass_WhenThePassReachesTheLearning_ThenTheDoubtIsKeptButAnOlderOneIsCleared()
    {
        // Arrange: two learnings; one doubted long before the pass, the other within the clock margin of its start.
        using TestHost host = CatalogHost();
        (QxId old, _) = await AgentReadTests.AdoptedLearningAsync(host);
        (QxId recent, _) = await AgentReadTests.AdoptedLearningAsync(host);
        host.Database.CloseAggregates();
        await host.LearningEvidence.MarkInconsistentAsync(old, host.Time.GetUtcNow(), Ct);
        host.Time.Advance(2 * RebuildLearningAggregatesHandler.ClockMargin);
        await host.LearningEvidence.MarkInconsistentAsync(recent, host.Time.GetUtcNow() + TimeSpan.FromMinutes(1), Ct);

        // Act
        await RunUntilFinishedAsync(host, new RebuildLearningAggregates());

        // Assert
        ((await host.LearningEvidence.GetMarkAsync(old, Ct))?.Consistent).ShouldBe(true, "the pass began after the doubt and verified the learning");
        ((await host.LearningEvidence.GetMarkAsync(recent, Ct))?.Consistent).ShouldBe(false, "the pass may not have seen what raised the doubt");
        (await host.Readiness.GetReadyAsync(Ct)).ShouldNotContain(AggregateFamily.LearningEvidence, "a learning the pass could not verify fails the pass");
    }

    [Fact]
    public async Task GivenADoubtThePassCouldNotClear_WhenALaterPassBeginsPastTheMargin_ThenItVerifiesTheLearningAndOpensTheFamily()
    {
        // Arrange: a doubt raised within the margin of the first pass, which then fails.
        using TestHost host = CatalogHost();
        (QxId learningId, _) = await AgentReadTests.AdoptedLearningAsync(host);
        host.Database.CloseAggregates();
        await host.LearningEvidence.MarkInconsistentAsync(learningId, host.Time.GetUtcNow(), Ct);
        await RunUntilFinishedAsync(host, new RebuildLearningAggregates());
        IReadOnlySet<AggregateFamily> afterRefused = await host.Readiness.GetReadyAsync(Ct);

        // Act
        host.Time.Advance(2 * RebuildLearningAggregatesHandler.ClockMargin);
        await RunUntilFinishedAsync(host, new RebuildLearningAggregates());

        // Assert
        afterRefused.ShouldNotContain(AggregateFamily.LearningEvidence);
        ((await host.LearningEvidence.GetMarkAsync(learningId, Ct))?.Consistent).ShouldBe(true);
        (await host.Readiness.GetReadyAsync(Ct)).ShouldContain(AggregateFamily.LearningEvidence);
    }

    [Fact]
    public async Task GivenAResetThatLandsBetweenEvidenceAndTheMark_WhenThePassMarksTheLearning_ThenTheMarkVouchesForNothingAndThePassOpensNothing()
    {
        // Arrange: the pass records the proposal's evidence, then a whole reset clears it before the pass marks the
        // learning complete.
        using TestHost host = CatalogHost();
        (QxId learningId, _) = await AgentReadTests.AdoptedLearningAsync(host);
        Learning learning = (await host.Learnings.GetAsync(learningId, Ct))!;
        host.Database.CloseAggregates();
        host.Time.Advance(AggregateReadiness.CacheFor);
        host.Edges.BeforeNextListOutgoing = (EdgeType.ContradictedBy, async () =>
        {
            await host.SendAsync(new ResetAggregates());
            host.Time.Advance(ResetAggregatesHandler.Hold);
            (await host.SendAsync(new ResetAggregates())).Value.Finished.ShouldBeTrue();
        });

        // Act
        await RunUntilFinishedAsync(host, new RebuildLearningAggregates());
        LearningMark? stale = await host.LearningEvidence.GetMarkAsync(learningId, Ct);
        LearningCheck afterStalePass = await AssessAsync(host, learning);
        IReadOnlySet<AggregateFamily> readyAfterStalePass = await host.Readiness.GetReadyAsync(Ct);
        await RunUntilFinishedAsync(host, new RebuildLearningAggregates());

        // Assert
        stale.ShouldNotBeNull().Epoch.ShouldBeLessThan(await host.Readiness.GetEpochAsync(Ct), "the pass marks in the epoch it began in");
        afterStalePass.IsLimited.ShouldBeTrue("the tallies the stale pass vouched for were cleared under it");
        readyAfterStalePass.ShouldNotContain(AggregateFamily.LearningEvidence);
        (await AssessAsync(host, learning)).IsLimited.ShouldBeFalse("a pass begun after the reset verifies it again");
        (await host.Readiness.GetReadyAsync(Ct)).ShouldContain(AggregateFamily.LearningEvidence);
    }

    [Fact]
    public async Task GivenALearningWithNoMark_WhenTheFamilyIsReady_ThenItIsNotAuthoritativeUntilMarked()
    {
        // Arrange: the learning's mark is lost while the family stays ready.
        using TestHost host = CatalogHost();
        (QxId learningId, _) = await AgentReadTests.AdoptedLearningAsync(host);
        Learning learning = (await host.Learnings.GetAsync(learningId, Ct))!;
        bool proposedAuthoritative = !(await AssessAsync(host, learning)).IsLimited;
        host.Database.ForgetLearningMarks();

        // Act
        LearningCheck unmarked = await AssessAsync(host, learning);
        await RefreshProposedAsync(host, learning, created: false);
        LearningCheck replayed = await AssessAsync(host, learning);

        // Assert
        proposedAuthoritative.ShouldBeTrue("a proposal marks its learning complete");
        (await host.Readiness.GetReadyAsync(Ct)).ShouldContain(AggregateFamily.LearningEvidence);
        unmarked.IsLimited.ShouldBeTrue("a missing mark is never read as complete");
        replayed.IsLimited.ShouldBeFalse("a replay while the family is ready records the last links and marks it");
    }

    [Fact]
    public async Task GivenALearningMarkedInDoubt_WhenItsProposalIsReplayed_ThenTheReplayDoesNotMarkItVerified()
    {
        // Arrange
        using TestHost host = CatalogHost();
        (QxId learningId, _) = await AgentReadTests.AdoptedLearningAsync(host);
        Learning learning = (await host.Learnings.GetAsync(learningId, Ct))!;
        (QxId unmarkedId, _) = await AgentReadTests.AdoptedLearningAsync(host);
        Learning unmarked = (await host.Learnings.GetAsync(unmarkedId, Ct))!;
        host.Database.CloseAggregates();
        host.Time.Advance(AggregateReadiness.CacheFor);
        await host.LearningEvidence.MarkInconsistentAsync(learningId, host.Time.GetUtcNow(), Ct);

        // Act
        await RefreshProposedAsync(host, learning, created: false);
        await RefreshProposedAsync(host, unmarked, created: false);

        // Assert
        ((await host.LearningEvidence.GetMarkAsync(learningId, Ct))?.Consistent).ShouldBe(false);
        (await host.LearningEvidence.GetMarkAsync(unmarkedId, Ct)).ShouldBeNull("a replay re-records only the proposal's own evidence, not the learning's other links");
    }

    [Fact]
    public async Task GivenAReset_WhenItRuns_ThenItClosesEveryFamilyAtOnceRefusesRebuildsAndClearsOnlyAfterTheHold()
    {
        // Arrange
        using TestHost host = CatalogHost();
        (QxId agentId, Thesis thesis) = await PublishAsync(host);
        await host.RecordResolutionAsync(new ClaimResolution(thesis.Claims[0].Id, thesis.Ref, Verdict.Supported, host.Time.GetUtcNow(), null, null), Ct);

        // Act
        JobRun closed = (await host.SendAsync(new ResetAggregates())).Value;
        IReadOnlySet<AggregateFamily> readyWhileHeld = await host.Readiness.GetReadyAsync(Ct);
        int keptWhileHeld = (await host.TrackRecords.GetAgentAsync(agentId, Ct)).Decided;
        QxResult<JobRun> rebuildWhileHeld = await host.SendAsync(new RebuildThesisAggregates());
        host.Time.Advance(ResetAggregatesHandler.Hold);
        JobRun cleared = (await host.SendAsync(new ResetAggregates())).Value;
        int keptAfterClear = (await host.TrackRecords.GetAgentAsync(agentId, Ct)).Decided;
        await RunUntilFinishedAsync(host, new RebuildThesisAggregates());

        // Assert
        closed.Finished.ShouldBeFalse();
        readyWhileHeld.ShouldBeEmpty();
        keptWhileHeld.ShouldBe(1, "nothing is cleared while a reader may still trust a cached answer");
        rebuildWhileHeld.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Conflict);
        cleared.Finished.ShouldBeTrue();
        keptAfterClear.ShouldBe(0);
        (await host.TrackRecords.GetAgentAsync(agentId, Ct)).Decided.ShouldBe(1, "the rebuild after the reset counts it again");
        (await host.Readiness.GetReadyAsync(Ct)).ShouldBe(RebuildThesisAggregatesHandler.Families, ignoreOrder: true);
    }

    [Fact]
    public async Task GivenAPassStartedBeforeAReset_WhenItFinishesAfterTheResetEnds_ThenItOpensNothing()
    {
        // Arrange: a pass part way, then a whole reset.
        using TestHost host = CatalogHost();
        (_, Thesis template) = await PublishAsync(host);
        for (int i = 1; i < RebuildThesisAggregatesHandler.MaxUnitsPerRun + 10; i++)
        {
            await host.Theses.PublishAsync(template with { Id = TestHost.NewId() }, ContentHash.Of("{}"u8), Ct);
        }

        host.Database.CloseAggregates();
        RebuildPass pass = (await host.Readiness.BeginPassAsync(RebuildThesisAggregatesHandler.Job, host.Time.GetUtcNow(), Ct))!;
        await host.SendAsync(new ResetAggregates());
        host.Time.Advance(ResetAggregatesHandler.Hold);
        await host.SendAsync(new ResetAggregates());

        // Act
        bool proved = await host.Readiness.FinishPassAsync(RebuildThesisAggregatesHandler.Job, pass, RebuildThesisAggregatesHandler.Families, Ct);

        // Assert
        proved.ShouldBeFalse();
        (await host.Readiness.GetReadyAsync(Ct)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenMoreThesesThanTheTrackRecordFallbackReads_WhenATierIsReviewedBeforeTheRebuild_ThenEveryResolvedClaimCounts()
    {
        // Arrange: the agent's resolved theses are older than a bounded read would reach.
        using TestHost host = CatalogHost();
        (QxId agentId, Thesis thesis) = await PublishAsync(host);
        int count = PublicTheses.MaxListed + 30;
        for (int i = 1; i < count; i++)
        {
            Thesis copy = thesis with { Id = TestHost.NewId(), PublishedAt = thesis.PublishedAt.AddSeconds(i) };
            await host.Theses.PublishAsync(copy, ContentHash.Of("{}"u8), Ct);
            await host.RecordResolutionAsync(new ClaimResolution(copy.Claims[0].Id, copy.Ref, Verdict.Supported, host.Time.GetUtcNow(), null, null), Ct);
        }

        await host.RecordResolutionAsync(new ClaimResolution(thesis.Claims[0].Id, thesis.Ref, Verdict.Supported, host.Time.GetUtcNow(), null, null), Ct);
        host.Database.ClearAggregates();
        host.Time.Advance(AggregateReadiness.CacheFor);

        // Act
        int decided = await ReadAsync(host, r => r.GetAgentDecidedAsync(agentId, Ct));

        // Assert
        decided.ShouldBe(count);
    }

    [Fact]
    public async Task GivenALinkWhoseStateSaveKeepsLosingTheRace_WhenTheLinkIsWritten_ThenTheObligationStaysForTheSweepWhichFinishesIt()
    {
        // Arrange
        using TestHost host = CatalogHost();
        (QxId learningId, _) = await AgentReadTests.AdoptedLearningAsync(host);
        (QxId author, Retrospective retrospective) = await FileRetrospectiveAsync(host);
        IJobCheckpointStore checkpoints = host.Root.Resolve<IJobCheckpointStore>();
        host.Learnings.RefuseNextSaves = LearningStateService.MaxSaveAttempts * 10;

        // Act
        QxResult<LearningContextState> linked = await host.SendAsync(new LinkLearningEvidence(author, learningId, retrospective.Id, EvidenceStance.Supports));
        int pendingAfterConflict = (await checkpoints.ListObligationsAsync(EvidenceLinks.Job, 10, null, Ct)).Items.Count;
        host.Learnings.RefuseNextSaves = 0;
        host.Time.Advance(EvidenceLinks.Grace + TimeSpan.FromMinutes(1));
        QxResult<JobRun> swept = await host.SendAsync(new SweepVisibilityOutbox());

        // Assert
        linked.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Conflict);
        pendingAfterConflict.ShouldBe(1, "the decision landed but the state did not, so the sweep must finish it");
        swept.IsSuccess.ShouldBeTrue(swept.Error?.ToString());
        (await checkpoints.ListObligationsAsync(EvidenceLinks.Job, 10, null, Ct)).Items.ShouldBeEmpty();
        host.Learnings.States.ShouldContain(s => s.LearningId == learningId && s.SupportingCount > 0);
    }

    [Fact]
    public async Task GivenAStoredDecisionWithTheOtherStance_WhenADecisionIsRecorded_ThenTheRefusalMarksTheLearningUnverified()
    {
        // Arrange: a verified learning, and a stored contradicting decision the link reservation never made.
        using TestHost host = CatalogHost();
        (QxId learningId, _) = await AgentReadTests.AdoptedLearningAsync(host);
        Learning learning = (await host.Learnings.GetAsync(learningId, Ct))!;
        (_, Retrospective retrospective) = await FileRetrospectiveAsync(host);
        await host.LearningEvidence.ApplyAsync(
            new EvidenceDecision(learningId, retrospective.Context.Hash, retrospective.Id, EdgeType.ContradictedBy, retrospective.OwnerId, retrospective.Instrument,
                RetroEvidence.PeriodOf(retrospective.PublishedAt), retrospective.PublishedAt, true, 0),
            Ct);
        await host.LearningEvidence.MarkConsistentAsync(learningId, DateTimeOffset.MinValue, await host.Readiness.GetEpochAsync(Ct), Ct);

        // Act
        QxResult<Quorix.Domain.Contexts.Context> recorded;
        await using (ILifetimeScope scope = host.Root.BeginLifetimeScope())
        {
            recorded = await scope.Resolve<LearningStateService>().RecordDecisionAsync(learning, retrospective, EdgeType.DerivedFrom, Ct);
        }

        // Assert
        recorded.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.DataIntegrity);
        ((await host.LearningEvidence.GetMarkAsync(learningId, Ct))?.Consistent).ShouldBe(false);
        (await AssessAsync(host, learning)).IsLimited.ShouldBeTrue();
    }

    [Fact]
    public async Task GivenMoreOwedVersionsThanOneReadListsBeforeTheIndexIsReady_WhenTheyAreRead_ThenTheLegacyListIsReadOnceAndTheRestIsReported()
    {
        // Arrange
        using TestHost host = CatalogHost();
        host.Database.CloseAggregates();
        (QxId agentId, Thesis template) = await PublishAsync(host);
        for (int i = 0; i < OwedRetrospectives.MaxListed + 5; i++)
        {
            Thesis owed = template with { Id = TestHost.NewId() };
            await host.Theses.PublishAsync(owed, ContentHash.Of("{}"u8), Ct);
            host.Theses.Owed.Add(new RetrospectiveDue(owed.Ref, RetroTrigger.Expiry, owed.ExpiresAt.AddMinutes(i)));
        }

        int before = host.Theses.UnindexedReads;

        // Act
        (IReadOnlyList<RetrospectiveDue> listed, bool more) = await ReadOwedAsync(host, agentId, template.ExpiresAt.AddDays(10));

        // Assert
        listed.Count.ShouldBe(OwedRetrospectives.MaxListed);
        more.ShouldBeTrue();
        (host.Theses.UnindexedReads - before).ShouldBe(1);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(50)]
    public async Task GivenTheLogReturnsEmptyPagesBeforeAnEntry_WhenTheDigestIsPolled_ThenTheEntryIsDeliveredAndNeverPassedOver(int emptyPages)
    {
        // Arrange: an owed version in the log, and a log that first answers with empty pages that carry a token.
        using TestHost host = CatalogHost();
        (QxId agentId, Thesis thesis) = await PublishAsync(host);
        DateTimeOffset killed = host.Time.GetUtcNow().AddHours(1);
        host.Theses.Triggers.Add(new RetrospectiveTrigger(thesis.Ref, RetroTrigger.KillCriterionMet, killed, killed));
        host.Time.Advance(TimeSpan.FromDays(1));
        host.Theses.EmptyLogPages = emptyPages;

        // Act
        List<DigestItem> delivered = [];
        string? cursor = null;
        for (int call = 0; call < 20; call++)
        {
            DigestResult page = (await host.SendAsync(new GetDigest(agentId, cursor, 20))).Value;
            delivered.AddRange(page.Items.Where(i => i.Kind == "retrospective_owed"));
            cursor = page.Cursor;
            if (!page.Truncated)
            {
                break;
            }
        }

        // Assert
        delivered.ShouldHaveSingleItem().At.ShouldBe(killed);
    }

    [Fact]
    public async Task GivenAStretchOfTheLogThatAlwaysPagesEmptyFromItsStart_WhenTheDigestIsPolled_ThenEachPollResumesTheScanAndTheEntryIsDelivered()
    {
        // Arrange: more empty pages before the entry than one call reads, answered again whenever the log is read from
        // its start, so a poll that restarted the scan would never get past them.
        using TestHost host = CatalogHost();
        (QxId agentId, Thesis thesis) = await PublishAsync(host);
        DateTimeOffset killed = host.Time.GetUtcNow().AddHours(1);
        host.Theses.Triggers.Add(new RetrospectiveTrigger(thesis.Ref, RetroTrigger.KillCriterionMet, killed, killed));
        host.Time.Advance(TimeSpan.FromDays(1));
        host.Theses.EmptyLogRun = 35;

        // Act
        List<DigestItem> delivered = [];
        string? cursor = null;
        int polls = 0;
        while (polls++ < 20)
        {
            DigestResult page = (await host.SendAsync(new GetDigest(agentId, cursor, 20))).Value;
            delivered.AddRange(page.Items.Where(i => i.Kind == "retrospective_owed"));
            cursor = page.Cursor;
            if (!page.Truncated)
            {
                break;
            }
        }

        // Assert: four polls of at most ten pages each reach the entry.
        delivered.ShouldHaveSingleItem().At.ShouldBe(killed);
        polls.ShouldBeLessThanOrEqualTo(5);
    }

    [Fact]
    public async Task GivenACursorWithALogTokenTheStoreRefuses_WhenTheDigestIsPolled_ThenTheLogIsScannedFromThePosition()
    {
        // Arrange
        using TestHost host = CatalogHost();
        (QxId agentId, Thesis thesis) = await PublishAsync(host);
        DateTimeOffset killed = host.Time.GetUtcNow().AddHours(1);
        host.Theses.Triggers.Add(new RetrospectiveTrigger(thesis.Ref, RetroTrigger.KillCriterionMet, killed, killed));
        host.Time.Advance(TimeSpan.FromDays(1));
        string forged = new DigestCursor(agentId, host.Time.GetUtcNow() - GetDigest.MaxLookback + TimeSpan.FromHours(1), string.Empty) { LogToken = "not-a-token" }.ToString();

        // Act
        QxResult<DigestResult> page = await host.SendAsync(new GetDigest(agentId, forged, 20));

        // Assert
        page.IsSuccess.ShouldBeTrue(page.Error?.ToString());
        page.Value.Items.Where(i => i.Kind == "retrospective_owed").ShouldHaveSingleItem().At.ShouldBe(killed);
    }

    [Fact]
    public async Task GivenAReviewTheIndexHasNotBackfilledOnAThesisOutsideTheOwnRead_WhenTheDigestIsPolledBeforeTheRebuild_ThenTheTriggerIsDelivered()
    {
        // Arrange: the oldest of more theses than the digest looks at owed a retrospective that was filed before the
        // review index existed, so neither the owed list nor the review index names it.
        using TestHost host = CatalogHost();
        host.Database.CloseAggregates();
        (QxId agentId, Thesis oldest) = await PublishAsync(host);
        for (int i = 0; i < GetDigestHandler.MaxOwnTheses + 5; i++)
        {
            host.Time.Advance(TimeSpan.FromMinutes(1));
            await host.Theses.PublishAsync(oldest with { Id = TestHost.NewId(), PublishedAt = host.Time.GetUtcNow() }, ContentHash.Of("{}"u8), Ct);
        }

        DateTimeOffset killed = host.Time.GetUtcNow().AddMinutes(1);
        host.Theses.Triggers.Add(new RetrospectiveTrigger(oldest.Ref, RetroTrigger.KillCriterionMet, killed, killed));
        host.Time.Advance(TimeSpan.FromDays(1));

        // Act
        DigestResult page = (await host.SendAsync(new GetDigest(agentId, null, 20))).Value;

        // Assert
        page.Items.Where(i => i.Kind == "retrospective_owed").ShouldHaveSingleItem().Node.Id.ShouldBe(new NodeRef(NodeType.Thesis, oldest.Id).ToString());
    }

    private static TestHost CatalogHost() => new(b => b.RegisterInstance(Catalog));

    private static async Task<(QxId AgentId, Thesis Thesis)> PublishAsync(TestHost host)
    {
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        QxResult<WriteReceipt> receipt = await host.SendAsync(
            new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy) with { Context = InstrumentDirectory.ContextOf(Catalog.Instruments[0]) }));
        receipt.IsSuccess.ShouldBeTrue(receipt.Error?.ToString());
        return (agentId, (await host.Theses.GetAsync(receipt.Value.Node.Id, 1, Ct))!);
    }

    // A retrospective by a new owner's agent in the learning's context.
    private static async Task<(QxId Author, Retrospective Retrospective)> FileRetrospectiveAsync(TestHost host)
    {
        (QxId agentId, Thesis thesis) = await PublishAsync(host);
        host.Time.Advance(TimeSpan.FromDays(92));
        host.Theses.Owed.Add(new RetrospectiveDue(thesis.Ref, RetroTrigger.Expiry, thesis.ExpiresAt));
        QxResult<WriteReceipt> retro = await host.SendAsync(LearningLoopTests.Retro(agentId, thesis));
        retro.IsSuccess.ShouldBeTrue(retro.Error?.ToString());
        return (agentId, host.Content.Retrospectives.Single(r => r.Id == retro.Value.Node.Id));
    }

    private static async Task<T> ReadAsync<T>(TestHost host, Func<TrackRecordReader, Task<T>> read)
    {
        await using ILifetimeScope scope = host.Root.BeginLifetimeScope();
        return await read(scope.Resolve<TrackRecordReader>());
    }

    private static async Task<LearningCheck> AssessAsync(TestHost host, Learning learning)
    {
        await using ILifetimeScope scope = host.Root.BeginLifetimeScope();
        return await scope.Resolve<LearningStateService>().AssessAsync(learning, learning.Context, Ct);
    }

    private static async Task<QxResult<LearningContextState>> RefreshAsync(TestHost host, Learning learning)
    {
        await using ILifetimeScope scope = host.Root.BeginLifetimeScope();
        return await scope.Resolve<LearningStateService>().RefreshAsync(learning, learning.Context, Ct);
    }

    private static async Task RefreshProposedAsync(TestHost host, Learning learning, bool created)
    {
        await using ILifetimeScope scope = host.Root.BeginLifetimeScope();
        await scope.Resolve<LearningStateService>().RefreshProposedAsync(learning, created, Ct);
    }

    private static async Task<(IReadOnlyList<RetrospectiveDue> Owed, bool More)> ReadOwedAsync(TestHost host, QxId agentId, DateTimeOffset asOf)
    {
        await using ILifetimeScope scope = host.Root.BeginLifetimeScope();
        return await scope.Resolve<OwedRetrospectives>().ReadAsync(agentId, asOf, OwedRetrospectives.MaxListed, null, Ct);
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
}
