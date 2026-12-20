// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Autofac;
using Quorix.Application.Configuration;
using Quorix.Application.Enforcement;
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
using Quorix.Domain.Storage;
using Quorix.Scoring.Learnings;

namespace Quorix.Application.Tests.Features;

/// <summary>
/// Evidence links and the retrospective log: conflicting evidence is never counted, an evidence link a crash left
/// half-written is finished by the scheduled sweep, and the digest reads the log past empty pages without passing over
/// or repeating an entry.
/// </summary>
public sealed class EvidenceAndDigestTests
{
    private static readonly MarketCatalog Catalog = new()
    {
        Markets = [new Market("NYSE", "New York Stock Exchange", ResolutionMode.DailyClose, "USD", "America/New_York", "test", null, 0)],
        Instruments = [new Instrument(TestHost.Ko, AssetClass.Equity, "USD", 1) { Name = "Coca-Cola" }],
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenARetrospectiveLinkedBothWays_WhenTheAggregatesRebuildRuns_ThenItIsNotCountedAndTheStateFollowsTheRestOfTheEvidence()
    {
        // Arrange: a contradicting edge to a retrospective the learning was proposed from, written before reservations.
        using TestHost host = CatalogHost();
        (QxId learningId, _) = await AgentReadTests.AdoptedLearningAsync(host);
        QxId proposedFrom = (await host.Learnings.GetAsync(learningId, Ct))!.DerivedFrom.Single();
        await host.Edges.AddAsync(
            new Edge(EdgeType.ContradictedBy, new NodeRef(NodeType.Learning, learningId), new NodeRef(NodeType.Retrospective, proposedFrom), host.Time.GetUtcNow(), null), Ct);
        LearningContextState saved = host.Learnings.States.Single(s => s.LearningId == learningId);
        await host.Maintenance.SetPublishingPausedAsync(true, Ct);

        // Act
        await RunUntilFinishedAsync(host, new RebuildAggregates());

        // Assert
        (await host.LearningEvidence.GetDecisionAsync(learningId, proposedFrom, Ct)).ShouldBeNull("conflicting evidence is not recorded either way");
        LearningContextState rebuilt = host.Learnings.States.Single(s => s.LearningId == learningId);
        rebuilt.SupportingCount.ShouldBe(saved.SupportingCount - 1, "the state is saved from what the tally counts, so reads and the saved state agree");
        rebuilt.ContradictingCount.ShouldBe(0);
    }

    [Fact]
    public async Task GivenARebuildThatLeftARetrospectiveLinkedBothWaysUncounted_WhenAVisibilityWalkReachesTheRetrospective_ThenItIsStillNotCounted()
    {
        // Arrange: the rebuild leaves no decision row for the retrospective linked both ways, so nothing in the tally
        // tells a later decision path that it conflicts.
        using TestHost host = CatalogHost();
        (QxId learningId, _) = await AgentReadTests.AdoptedLearningAsync(host);
        QxId proposedFrom = (await host.Learnings.GetAsync(learningId, Ct))!.DerivedFrom.Single();
        await host.Edges.AddAsync(
            new Edge(EdgeType.ContradictedBy, new NodeRef(NodeType.Learning, learningId), new NodeRef(NodeType.Retrospective, proposedFrom), host.Time.GetUtcNow(), null), Ct);
        await host.Maintenance.SetPublishingPausedAsync(true, Ct);
        await RunUntilFinishedAsync(host, new RebuildAggregates());
        LearningContextState rebuilt = host.Learnings.States.Single(s => s.LearningId == learningId);
        QxId author = host.Content.Retrospectives.Single(r => r.Id == proposedFrom).AgentId;

        // Act: a walk of the retrospective's author records the evidence of every learning linked to it again.
        QxResult<JobRun> queued = await host.SendAsync(new QueueVisibilityRecompute(new NodeRef(NodeType.Agent, author)));
        await host.DrainVisibilityAsync();

        // Assert
        queued.IsSuccess.ShouldBeTrue(queued.Error?.ToString());
        (await host.LearningEvidence.GetDecisionAsync(learningId, proposedFrom, Ct)).ShouldBeNull("the opposing link is checked on every decision path, not only by the rebuild");
        host.Learnings.States.Single(s => s.LearningId == learningId).SupportingCount.ShouldBe(rebuilt.SupportingCount);
    }

    [Fact]
    public async Task GivenACountedSupportThenAnOppositeLink_WhenTheAuthorIsBannedAndOverturned_ThenTheSupportStaysWithdrawn()
    {
        // Arrange: a counted supporting link, then a contradicting edge for the same retrospective (written by hand: the
        // link handler refuses it), then a walk of the author that meets the conflict and withdraws the support.
        using TestHost host = CatalogHost();
        (QxId learningId, _) = await AgentReadTests.AdoptedLearningAsync(host);
        (QxId author, Retrospective retrospective) = await FileRetrospectiveAsync(host);
        QxResult<LearningContextState> linked = await host.SendAsync(new LinkLearningEvidence(author, learningId, retrospective.Id, EvidenceStance.Supports));
        linked.IsSuccess.ShouldBeTrue(linked.Error?.ToString());
        int supportingWhenLinked = linked.Value.SupportingCount;
        await host.Edges.AddAsync(
            new Edge(EdgeType.ContradictedBy, new NodeRef(NodeType.Learning, learningId), new NodeRef(NodeType.Retrospective, retrospective.Id), host.Time.GetUtcNow(), null), Ct);
        NodeRef agent = new(NodeType.Agent, author);
        await host.SendAsync(new QueueVisibilityRecompute(agent));
        await host.DrainVisibilityAsync();
        EvidenceDecision? afterConflict = await host.LearningEvidence.GetDecisionAsync(learningId, retrospective.Id, Ct);
        int supportingAfterConflict = host.Learnings.States.Single(s => s.LearningId == learningId && s.Context.Hash == retrospective.Context.Hash).SupportingCount;

        // Act: a ban and its overturn walk the author again, each with a later generation.
        EnforcementAction ban = await host.ApplySanctionAsync(new SanctionDecision(agent, SanctionStep.AgentBan, "fund_extraction", [agent], DecisionMaker.Human, [TestHost.NewId()], null));
        await host.DrainVisibilityAsync();
        bool countedWhileBanned = (await host.LearningEvidence.GetDecisionAsync(learningId, retrospective.Id, Ct))!.Counted;
        await host.OverturnAsync(ban);
        await host.DrainVisibilityAsync();

        // Assert
        afterConflict.ShouldNotBeNull().Counted.ShouldBeFalse("the conflict withdraws the counted support");
        supportingAfterConflict.ShouldBe(supportingWhenLinked - 1, "and the context's state follows");
        countedWhileBanned.ShouldBeFalse();
        (await host.LearningEvidence.GetDecisionAsync(learningId, retrospective.Id, Ct))!.Counted.ShouldBeFalse("an overturn does not count a retrospective linked both ways");
        host.Learnings.States.Single(s => s.LearningId == learningId && s.Context.Hash == retrospective.Context.Hash).SupportingCount.ShouldBe(supportingAfterConflict);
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
    public async Task GivenAStoredDecisionWithTheOtherStance_WhenADecisionIsRecorded_ThenItIsRefusedAsAnIntegrityConflictAndTheDecisionIsKept()
    {
        // Arrange: a learning, and a stored contradicting decision the link reservation never made.
        using TestHost host = CatalogHost();
        (QxId learningId, _) = await AgentReadTests.AdoptedLearningAsync(host);
        Learning learning = (await host.Learnings.GetAsync(learningId, Ct))!;
        (_, Retrospective retrospective) = await FileRetrospectiveAsync(host);
        await host.LearningEvidence.ApplyAsync(
            new EvidenceDecision(learningId, retrospective.Context.Hash, retrospective.Id, EdgeType.ContradictedBy, retrospective.OwnerId, retrospective.Instrument,
                RetroEvidence.PeriodOf(retrospective.PublishedAt), retrospective.PublishedAt, true, 0),
            Ct);

        // Act
        QxResult<Quorix.Domain.Contexts.Context> recorded;
        await using (ILifetimeScope scope = host.Root.BeginLifetimeScope())
        {
            recorded = await scope.Resolve<LearningStateService>().RecordDecisionAsync(learning, retrospective, EdgeType.DerivedFrom, Ct);
        }

        // Assert
        recorded.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.DataIntegrity);
        (await host.LearningEvidence.GetDecisionAsync(learningId, retrospective.Id, Ct)).ShouldNotBeNull().Stance.ShouldBe(EdgeType.ContradictedBy, "the stored decision is left as it was");
    }

    [Fact]
    public async Task GivenMoreOwedRetrospectivesThanOnePage_WhenReviewsAreFiledWhileTheDigestIsPagedToTheEnd_ThenEveryOwedVersionIsDeliveredOnce()
    {
        // Arrange: more owed versions than the agent's own listing shows and than one page returns,, read from the
        // retrospective log. The first version was killed
        // before it expired, so it owes a retrospective twice over but is delivered once.
        using TestHost host = CatalogHost();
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
        // owed list.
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
            }

            if (!page.Value.Truncated)
            {
                break;
            }
        }

        // Assert
        owed.Distinct().Count().ShouldBe(count);
        owed.Count.ShouldBe(count, "the log is read in key order from the cursor, so nothing is delivered twice");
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
        string expired = new DigestCursor(agentId, host.Time.GetUtcNow() - GetDigest.MaxLookback - TimeSpan.FromHours(1), string.Empty) { LogToken = "not-a-token" }.ToString();

        // Act
        QxResult<DigestResult> page = await host.SendAsync(new GetDigest(agentId, forged, 20));
        QxResult<DigestResult> tooOld = await host.SendAsync(new GetDigest(agentId, expired, 20));

        // Assert: the position is the cursor's own, so restarting the scan there skips nothing; an expired cursor is
        // still refused, whatever token it carries.
        page.IsSuccess.ShouldBeTrue(page.Error?.ToString());
        page.Value.Items.Where(i => i.Kind == "retrospective_owed").ShouldHaveSingleItem().At.ShouldBe(killed);
        tooOld.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.CursorExpired);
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
