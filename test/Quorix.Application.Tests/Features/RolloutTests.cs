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
    public async Task GivenARetrospectiveLinkedBothWays_WhenTheLearningRebuildRuns_ThenItIsNotCountedTheStateIsKeptAndTheLearningStaysUnverified()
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
        (await host.LearningEvidence.GetRebuiltAsync(learningId, Ct)).ShouldBe(false);
        (await host.LearningEvidence.GetDecisionAsync(learningId, proposedFrom, Ct)).ShouldBeNull("conflicting evidence is not recorded either way");
        host.Learnings.States.Single(s => s.LearningId == learningId).ShouldBe(saved);
        check.IsLimited.ShouldBeTrue();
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

    [Fact]
    public async Task GivenMoreOwedRetrospectivesThanOneSourcePage_WhenTheDigestIsPagedToTheEnd_ThenEveryOwedVersionIsDelivered()
    {
        // Arrange: the newest theses come through the agent's own listing and the earliest owed through the first page
        // of the owed list; the ones in between come only from the later pages of that list.
        using TestHost host = CatalogHost();
        (QxId agentId, Thesis template) = await PublishAsync(host);
        int count = GetDigestHandler.MaxOwnTheses + GetDigestHandler.MaxOwedSources + 20;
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

        host.Time.Advance(template.ExpiresAt - host.Time.GetUtcNow() + TimeSpan.FromDays(1));

        // Act
        HashSet<string> owed = [];
        string? cursor = null;
        for (int call = 0; call < 50; call++)
        {
            QxResult<DigestResult> page = await host.SendAsync(new GetDigest(agentId, cursor, GetDigest.MaxMaxItems));
            page.IsSuccess.ShouldBeTrue(page.Error?.ToString());
            owed.UnionWith(page.Value.Items.Where(i => i.Kind == "retrospective_owed").Select(i => i.Id));
            cursor = page.Value.Cursor;
            if (!page.Value.Truncated)
            {
                break;
            }
        }

        // Assert
        owed.Count.ShouldBe(count);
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
