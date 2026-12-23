// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Microsoft.Extensions.Logging;
using Quorix.Application.Enforcement;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Features.ReplayAcceptedWrite;
using Quorix.Application.Results;
using Quorix.Application.Tests.Fakes;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Features;

/// <summary>The enforcement ledger's listing: every way an action gets its row, a stop at each step, and the rebuild.</summary>
public sealed class EnforcementListTests
{
    private const string Unsure = "The rumour is the numbers leaked early.";

    private static readonly QxId Reviewer = TestHost.NewId();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAnAgentBan_WhenItIsAppliedAndOverturned_ThenOnlyTheOriginalIsListedWithItsOwner()
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();

        EnforcementAction ban = await host.ApplySanctionAsync(Ban(agentId));
        await host.OverturnAsync(ban);

        EnforcementListEntry row = (await ListedAsync(host)).ShouldHaveSingleItem();
        (row.ActionId, row.Subject, row.Step, row.OwnerId, row.ListedAt).ShouldBe((ban.Id, ban.Subject, SanctionStep.AgentBan, (QxId?)ownerId, host.Time.GetUtcNow()));
        EnforcementListOrder.WeekOf(row.ListingId.Timestamp).ShouldBe(EnforcementListOrder.WeekOf(ban.StartsAt));
        host.Enforcement.All.Count.ShouldBeGreaterThan(1);
    }

    [Fact]
    public async Task GivenAnOwnerBan_WhenItIsApplied_ThenTheOwnerIsTheSubjectItself()
    {
        using TestHost host = new();
        (_, QxId ownerId) = await host.SeedAgentAsync();
        NodeRef owner = new(NodeType.Owner, ownerId);

        await host.ApplySanctionAsync(new(owner, SanctionStep.OwnerBan, "fund_extraction", [owner], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], null));

        (await ListedAsync(host)).ShouldHaveSingleItem().OwnerId.ShouldBe(ownerId);
    }

    [Fact]
    public async Task GivenAQuarantinedPublication_WhenItIsPublishedAndReplayed_ThenItIsListedOnceUnderItsAuthorsOwner()
    {
        // The quarantine is applied before the thesis is stored, so its author can come only from the write.
        using TestHost host = new();
        (QxId ownerId, _) = await PublishQuarantinedAsync(host);
        AcceptedWrite message = host.Accepted.Enqueued.Single().Message;
        (await ListedAsync(host)).ShouldHaveSingleItem().OwnerId.ShouldBe(ownerId);

        host.Time.Advance(TimeSpan.FromHours(3));
        (await host.SendAsync(new ReplayAcceptedWrite(message))).Value.ShouldBe(ReplayOutcome.Completed);

        (await ListedAsync(host)).ShouldHaveSingleItem().ActionId.ShouldBe(message.Quarantine!.ActionId);
    }

    [Theory]
    [InlineData(StopPoint.BeforeTheRow)]
    [InlineData(StopPoint.BeforeTheAction)]
    [InlineData(StopPoint.BeforeTheEffects)]
    public async Task GivenABanThatStoppedPartWay_WhenItIsRetried_ThenItIsAppliedAndListedOnce(StopPoint stop)
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();
        FixedSanction fixedAs = new(TestHost.NewId(), host.Time.GetUtcNow(), TestHost.RulesVersion);
        StopAt(host, stop, agentId);
        await Should.ThrowAsync<IOException>(() => ApplyFixedAsync(host, Ban(agentId), fixedAs));
        host.Enforcement.All.Count.ShouldBe(stop == StopPoint.BeforeTheEffects ? 1 : 0);
        (await ListedAsync(host)).Count.ShouldBe(stop == StopPoint.BeforeTheRow ? 0 : 1);
        host.Agents.All.Single().Tier.ShouldBe(TrustTier.Active);

        // Act
        QxResult<EnforcementAction> retry = await ApplyFixedAsync(host, Ban(agentId), fixedAs);

        // Assert
        retry.IsSuccess.ShouldBeTrue(retry.Error?.ToString());
        host.Agents.All.Single().Tier.ShouldBe(TrustTier.Banned);
        host.Enforcement.All.ShouldHaveSingleItem().Id.ShouldBe(fixedAs.ActionId);
        (await ListedAsync(host)).ShouldHaveSingleItem().ActionId.ShouldBe(fixedAs.ActionId);
    }

    [Theory]
    [InlineData(StopPoint.BeforeTheRow)]
    [InlineData(StopPoint.BeforeTheAction)]
    public async Task GivenAStoredWriteWhoseQuarantineStopsPartWay_WhenTheMessageIsReplayedAgain_ThenItIsAppliedAndListed(StopPoint stop)
    {
        // Arrange: the thesis is stored, but nothing of its quarantine is; the first replay stops.
        using TestHost host = new();
        await PublishQuarantinedAsync(host);
        AcceptedWrite stored = host.Accepted.Enqueued.Single().Message;
        host.Enforcement.Clear();
        AcceptedWrite message = stored with { Quarantine = stored.Quarantine! with { ActionId = TestHost.NewId() } };
        StopAt(host, stop, default);
        await Should.ThrowAsync<IOException>(() => host.SendAsync(new ReplayAcceptedWrite(message)));
        host.Enforcement.All.ShouldBeEmpty();

        // Act
        ReplayOutcome replay = (await host.SendAsync(new ReplayAcceptedWrite(message))).Value;

        // Assert
        replay.ShouldBe(ReplayOutcome.Completed);
        host.Enforcement.All.ShouldHaveSingleItem().Id.ShouldBe(message.Quarantine!.ActionId);
        (await ListedAsync(host)).Count(e => e.ActionId == message.Quarantine.ActionId).ShouldBe(1);
    }

    [Fact]
    public async Task GivenAPublicationWhoseRowCannotBeWritten_WhenItIsSent_ThenItFailsAndNothingIsVisible()
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        host.EnforcementList.FailNextAdd = new IOException("Storage is unavailable.");

        await Should.ThrowAsync<IOException>(() => host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy) with { Summary = Unsure })));

        NodeRef thesis = host.Accepted.Enqueued.Single().Message.Node;
        (await host.Theses.GetAsync(thesis.Id, null, Ct)).ShouldBeNull();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAnActionRecordedBeforeTheLedgerExisted_WhenItIsRetried_ThenItIsListedAlsoWhenOverturned(bool overturned)
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();
        EnforcementAction ban = Recorded(new NodeRef(NodeType.Agent, agentId), host.Time.GetUtcNow());
        await host.Enforcement.AppendAsync(ban, Ct);
        if (overturned)
        {
            await host.OverturnAsync(ban);
        }

        host.Time.Advance(TimeSpan.FromDays(14));

        // Act
        QxResult<EnforcementAction> retry = await ApplyFixedAsync(host, Ban(agentId), new FixedSanction(ban.Id, ban.StartsAt, TestHost.RulesVersion));

        // Assert: placed in the week it was decided, and marked as listed only now.
        retry.IsSuccess.ShouldBeTrue(retry.Error?.ToString());
        EnforcementListEntry row = (await ListedAsync(host)).ShouldHaveSingleItem();
        EnforcementListOrder.WeekOf(row.ListingId.Timestamp).ShouldBe(EnforcementListOrder.WeekOf(ban.StartsAt));
        row.ListedAt.ShouldBe(host.Time.GetUtcNow());
    }

    [Fact]
    public async Task GivenABanWhoseRowIsWrittenAfterTheWeekEnded_WhenItIsListed_ThenTheRowIsDatedByTheInsertAndNotByTheCall()
    {
        // Arrange: Monday comes between the start of the call and the insert.
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();
        host.EnforcementList.BeforeNextAdd = () =>
        {
            host.Time.Advance(TimeSpan.FromDays(7));
            return Task.CompletedTask;
        };

        // Act
        EnforcementAction ban = await host.ApplySanctionAsync(Ban(agentId));

        // Assert
        EnforcementListEntry row = (await ListedAsync(host)).ShouldHaveSingleItem();
        EnforcementListOrder.WeekOf(row.ListingId.Timestamp).ShouldBe(EnforcementListOrder.WeekOf(ban.StartsAt));
        row.ListedAt.ShouldBe(host.Time.GetUtcNow());
        host.Time.GetUtcNow().ShouldBe(ban.StartsAt.AddDays(7));
    }

    [Fact]
    public async Task GivenAnAgentWhoseProfileIsDamaged_WhenItIsSanctioned_ThenTheActionIsRecordedAndListedWithoutAnOwner()
    {
        CapturingLogger<EnforcementLister> logger = new();
        using TestHost host = new(builder => builder.RegisterInstance(logger).As<ILogger<EnforcementLister>>());
        (QxId agentId, _) = await host.SeedAgentAsync();
        host.Agents.FailReadOf = (agentId, new InvalidDataException("The row is malformed."));
        NodeRef agent = new(NodeType.Agent, agentId);

        EnforcementAction action = await host.ApplySanctionAsync(new(agent, SanctionStep.Notice, "spam", [agent], DecisionMaker.Automated, [], null));

        (await ListedAsync(host)).ShouldHaveSingleItem().OwnerId.ShouldBeNull();
        (LogLevel level, EventId eventId, string message) = logger.Entries.ShouldHaveSingleItem();
        (level, eventId.Id).ShouldBe((LogLevel.Error, 3120));
        message.ShouldContain(nameof(InvalidDataException));
        logger.Exceptions.ShouldBeEmpty("an exception's message can hold agent text");
        message.ShouldContain(new NodeRef(NodeType.EnforcementAction, action.Id).ToString());
    }

    [Theory]
    [InlineData(-1L, true)]
    [InlineData(0L, true)]
    [InlineData(1L, false)]
    [InlineData(TimeSpan.TicksPerMinute * 5, false)]
    [InlineData(null, false)]
    public async Task GivenAnAgentClaimedShortlyBeforeItsAction_WhenItIsListed_ThenTheOwnerIsRecordedOnlyWhenTheClaimHadSurelyEnded(long? ticksInsideTheMargin, bool known)
    {
        // Arrange: a claim is dated when its request starts, and binds the owner only at its end.
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        var stored = (await host.Agents.GetAsync(agentId, Ct))!;
        DateTimeOffset? claimedAt = ticksInsideTheMargin is { } ticks ? host.Time.GetUtcNow() - EnforcementLister.ClaimMargin + TimeSpan.FromTicks(ticks) : null;
        await host.Agents.UpdateAsync(stored.Value with { ClaimedAt = claimedAt }, stored.Version, Ct);
        NodeRef agent = new(NodeType.Agent, agentId);

        // Act
        await host.ApplySanctionAsync(new(agent, SanctionStep.Notice, "spam", [agent], DecisionMaker.Automated, [], null));

        // Assert
        (await ListedAsync(host)).ShouldHaveSingleItem().OwnerId.ShouldBe(known ? ownerId : null);
    }

    [Fact]
    public async Task GivenAStorageFaultWhileTheOwnerIsRead_WhenAnAgentIsSanctioned_ThenTheCallFailsAndNothingIsListed()
    {
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();
        host.Agents.FailReadOf = (agentId, new IOException("Storage is unavailable."));
        NodeRef agent = new(NodeType.Agent, agentId);

        await Should.ThrowAsync<IOException>(() => host.ApplySanctionAsync(new(agent, SanctionStep.Notice, "spam", [agent], DecisionMaker.Automated, [], null)));

        (await ListedAsync(host)).ShouldBeEmpty();
        host.Enforcement.All.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenActionsRecordedBeforeTheLedgerExisted_WhenTheRebuildRunsTwice_ThenEachOriginalIsListedOnceAsOfTheRebuild()
    {
        // Arrange: an overturned ban, and a quarantine whose author is found through the stored thesis.
        CapturingLogger<RebuildEnforcementListHandler> logger = new();
        using TestHost host = new(builder => builder.RegisterInstance(logger).As<ILogger<RebuildEnforcementListHandler>>());
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        EnforcementAction ban = Recorded(new NodeRef(NodeType.Agent, agentId), host.Time.GetUtcNow());
        await host.Enforcement.AppendAsync(ban, Ct);
        await host.OverturnAsync(ban);
        (QxId author, NodeRef thesis) = await PublishQuarantinedAsync(host);
        EnforcementAction quarantine = Recorded(thesis, host.Time.GetUtcNow()) with { Step = SanctionStep.ContentQuarantine };
        await host.Enforcement.AppendAsync(quarantine, Ct);
        host.Time.Advance(TimeSpan.FromDays(30));

        // Act
        JobRun first = (await host.SendAsync(new RebuildEnforcementList())).Value;
        JobRun second = (await host.SendAsync(new RebuildEnforcementList())).Value;

        // Assert
        (first.Finished, second.Finished).ShouldBe((true, true));
        IReadOnlyList<EnforcementListEntry> rows = await ListedAsync(host);
        rows.Select(r => r.ActionId).ShouldBe(host.Enforcement.All.Where(a => a.Supersedes is null).Select(a => a.Id), ignoreOrder: true);
        EnforcementListEntry banRow = rows.Single(r => r.ActionId == ban.Id);
        (banRow.OwnerId, banRow.ListedAt).ShouldBe(((QxId?)ownerId, host.Time.GetUtcNow()));
        rows.Single(r => r.ActionId == quarantine.Id).OwnerId.ShouldBe(author);
        logger.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenMoreActionsThanOneRunLooksAt_WhenTheRebuildIsStartedAgain_ThenItResumesAndFinishes()
    {
        using TestHost host = new();
        await RecordAsync(host, RebuildEnforcementListHandler.MaxPerRun + 1);

        JobRun first = (await host.SendAsync(new RebuildEnforcementList())).Value;
        JobRun second = (await host.SendAsync(new RebuildEnforcementList())).Value;

        first.ShouldBe(new JobRun(RebuildEnforcementListHandler.MaxPerRun, false));
        second.ShouldBe(new JobRun(1, true));
        (await ListedAsync(host)).Count.ShouldBe(RebuildEnforcementListHandler.MaxPerRun + 1);
    }

    [Fact]
    public async Task GivenEmptyStoragePages_WhenTheRebuildRuns_ThenItStopsAtThePageBudgetAndResumes()
    {
        using TestHost host = new();
        await RecordAsync(host, 1);
        host.Enforcement.EmptyPages = RebuildEnforcementListHandler.MaxPagesPerRun + 3;

        JobRun first = (await host.SendAsync(new RebuildEnforcementList())).Value;
        int reads = host.Enforcement.ListAllReads;
        JobRun second = (await host.SendAsync(new RebuildEnforcementList())).Value;

        first.Finished.ShouldBeFalse();
        reads.ShouldBe(RebuildEnforcementListHandler.MaxPagesPerRun);
        second.Finished.ShouldBeTrue();
        (await ListedAsync(host)).ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenAnActionThatFailsOnItsOwnData_WhenTheRebuildRuns_ThenItIsLoggedAndTheRestIsListed(bool rowUnreadable)
    {
        CapturingLogger<RebuildEnforcementListHandler> logger = new();
        using TestHost host = new(builder => builder.RegisterInstance(logger).As<ILogger<RebuildEnforcementListHandler>>());
        EnforcementAction damaged = Recorded(new NodeRef(NodeType.Agent, TestHost.NewId()), rowUnreadable ? host.Time.GetUtcNow() : DateTimeOffset.UnixEpoch.AddDays(-30));
        await host.Enforcement.AppendAsync(damaged, Ct);
        QxId sound = (await RecordAsync(host, 1)).Single();
        if (rowUnreadable)
        {
            host.Enforcement.DamagedAction = damaged.Id;
        }

        JobRun run = (await host.SendAsync(new RebuildEnforcementList())).Value;

        run.ShouldBe(new JobRun(2, true));
        (await ListedAsync(host)).ShouldHaveSingleItem().ActionId.ShouldBe(sound);
        (LogLevel level, EventId eventId, string message) = logger.Entries.ShouldHaveSingleItem();
        (level, eventId.Id).ShouldBe((LogLevel.Error, 3121));
        message.ShouldContain(new NodeRef(NodeType.EnforcementAction, damaged.Id).ToString());
        message.ShouldContain(rowUnreadable ? "unreadable row" : nameof(ArgumentOutOfRangeException));
        logger.Exceptions.ShouldBeEmpty("an exception's message can hold agent text");
    }

    [Fact]
    public async Task GivenAListWriteThatFailsLikeDamagedData_WhenTheRebuildRuns_ThenTheRunStopsAndTheNextOneListsTheAction()
    {
        CapturingLogger<RebuildEnforcementListHandler> logger = new();
        using TestHost host = new(builder => builder.RegisterInstance(logger).As<ILogger<RebuildEnforcementListHandler>>());
        IReadOnlyList<QxId> actions = await RecordAsync(host, 2);
        host.EnforcementList.FailNextAdd = new InvalidOperationException("The table refused the row.");

        await Should.ThrowAsync<InvalidOperationException>(() => host.SendAsync(new RebuildEnforcementList()));
        JobRun run = (await host.SendAsync(new RebuildEnforcementList())).Value;

        run.ShouldBe(new JobRun(2, true));
        (await ListedAsync(host)).Select(e => e.ActionId).ShouldBe(actions, ignoreOrder: true);
        logger.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAnotherRunThatMovesThePosition_WhenAPageIsDone_ThenThisRunStopsUnfinishedAndLeavesThatPosition()
    {
        // Arrange: pages of 100; the other run saves while this one is on its first page.
        using TestHost host = new();
        await RecordAsync(host, 110);
        host.EnforcementList.BeforeNextAdd = () => host.Checkpoints.SaveAsync(RebuildEnforcementListHandler.Job, "elsewhere", null, Ct);

        // Act
        JobRun run = (await host.SendAsync(new RebuildEnforcementList())).Value;

        // Assert
        run.ShouldBe(new JobRun(100, false));
        (await ListedAsync(host)).Count.ShouldBe(100);
        (await host.Checkpoints.GetAsync(RebuildEnforcementListHandler.Job, Ct))!.Value.ShouldBe("elsewhere");
    }

    [Fact]
    public async Task GivenTwoPages_WhenTheRebuildReadsTheSecond_ThenThePositionAfterTheFirstIsAlreadySaved()
    {
        using TestHost host = new();
        IReadOnlyList<QxId> actions = await RecordAsync(host, 110);
        string? saved = null;
        string? second = null;
        host.Enforcement.BeforeListAll = async token =>
        {
            second = token;
            saved = (await host.Checkpoints.GetAsync(RebuildEnforcementListHandler.Job, Ct))?.Value;
        };

        (await host.SendAsync(new RebuildEnforcementList())).Value.ShouldBe(new JobRun(110, true));

        second.ShouldNotBeNull();
        saved.ShouldBe(second);
        (await ListedAsync(host)).Select(e => e.ActionId).ShouldBe(actions, ignoreOrder: true);
    }

    [Fact]
    public async Task GivenAStorageFaultPartWay_WhenTheRebuildIsStartedAgain_ThenItGoesOnFromThePageItStoppedOn()
    {
        // Arrange: pages of 100, and the fault is on the second one.
        using TestHost host = new();
        IReadOnlyList<QxId> actions = await RecordAsync(host, 110);
        QxId last = host.Enforcement.All[^1].Subject.Id;
        host.Agents.FailReadOf = (last, new IOException("Storage is unavailable."));
        await Should.ThrowAsync<IOException>(() => host.SendAsync(new RebuildEnforcementList()));
        host.Agents.FailReadOf = null;

        // Act
        JobRun run = (await host.SendAsync(new RebuildEnforcementList())).Value;

        // Assert
        run.ShouldBe(new JobRun(10, true));
        (await ListedAsync(host)).Select(e => e.ActionId).ShouldBe(actions, ignoreOrder: true);
    }

    [Fact]
    public async Task GivenADamagedOrderKey_WhenAnAgentIsBannedAndTheBanRetried_ThenItTakesEffectAndTheRebuildListsItOnceTheKeyIsBack()
    {
        // Arrange
        CapturingLogger<EnforcementLister> logger = new();
        using TestHost host = new(builder => builder.RegisterInstance(logger).As<ILogger<EnforcementLister>>());
        (QxId agentId, _) = await host.SeedAgentAsync();
        FixedSanction fixedAs = new(TestHost.NewId(), host.Time.GetUtcNow(), TestHost.RulesVersion);
        host.HashKeys.Failure = DamagedKey();

        // Act
        QxResult<EnforcementAction> ban = await ApplyFixedAsync(host, Ban(agentId), fixedAs);
        QxResult<EnforcementAction> retry = await ApplyFixedAsync(host, Ban(agentId), fixedAs);

        // Assert
        (ban.IsSuccess, retry.IsSuccess).ShouldBe((true, true));
        host.Agents.All.Single().Tier.ShouldBe(TrustTier.Banned);
        host.Enforcement.All.ShouldHaveSingleItem();
        (await ListedAsync(host)).ShouldBeEmpty();
        logger.Entries.Count.ShouldBe(2);
        logger.Exceptions.ShouldBeEmpty("only the exception's type is logged");
        logger.Entries.ShouldAllBe(e => e.Level == LogLevel.Error && e.EventId.Id == 3122
            && e.Message.Contains(new NodeRef(NodeType.EnforcementAction, fixedAs.ActionId).ToString(), StringComparison.Ordinal)
            && e.Message.Contains(RebuildEnforcementListHandler.Job, StringComparison.Ordinal));

        host.HashKeys.Failure = null;
        (await host.SendAsync(new RebuildEnforcementList())).Value.Finished.ShouldBeTrue();
        (await ListedAsync(host)).ShouldHaveSingleItem().ActionId.ShouldBe(fixedAs.ActionId);
    }

    [Fact]
    public async Task GivenADamagedOrderKey_WhenAQuarantinedThesisIsPublishedAndReplayed_ThenBothSucceedAndTheQuarantineHolds()
    {
        using TestHost host = new();
        host.HashKeys.Failure = DamagedKey();

        (_, NodeRef thesis) = await PublishQuarantinedAsync(host);
        AcceptedWrite message = host.Accepted.Enqueued.Single().Message;
        host.Enforcement.Clear();
        ReplayOutcome replay = (await host.SendAsync(new ReplayAcceptedWrite(message))).Value;

        replay.ShouldBe(ReplayOutcome.Completed);
        EnforcementAction quarantine = host.Enforcement.All.ShouldHaveSingleItem();
        (quarantine.Subject, quarantine.IsInForceAt(host.Time.GetUtcNow())).ShouldBe((thesis, true));
        (await ListedAsync(host)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAnOrderKeyThatCannotBeReached_WhenABanIsApplied_ThenItFailsAndARetryAppliesAndListsIt()
    {
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();
        FixedSanction fixedAs = new(TestHost.NewId(), host.Time.GetUtcNow(), TestHost.RulesVersion);
        host.HashKeys.Failure = new IOException("Storage is unavailable.");
        await Should.ThrowAsync<IOException>(() => ApplyFixedAsync(host, Ban(agentId), fixedAs));
        host.Enforcement.All.ShouldBeEmpty();
        host.HashKeys.Failure = null;

        (await ApplyFixedAsync(host, Ban(agentId), fixedAs)).IsSuccess.ShouldBeTrue();

        host.Agents.All.Single().Tier.ShouldBe(TrustTier.Banned);
        (await ListedAsync(host)).ShouldHaveSingleItem().ActionId.ShouldBe(fixedAs.ActionId);
    }

    [Fact]
    public async Task GivenADamagedOrderKey_WhenTheRebuildRuns_ThenItFailsAndTheNextRunListsEveryAction()
    {
        CapturingLogger<RebuildEnforcementListHandler> logger = new();
        using TestHost host = new(builder => builder.RegisterInstance(logger).As<ILogger<RebuildEnforcementListHandler>>());
        IReadOnlyList<QxId> actions = await RecordAsync(host, 2);
        host.HashKeys.Failure = DamagedKey();

        await Should.ThrowAsync<EnforcementListKeyDamagedException>(() => host.SendAsync(new RebuildEnforcementList()));
        logger.Entries.ShouldBeEmpty();
        host.HashKeys.Failure = null;
        JobRun run = (await host.SendAsync(new RebuildEnforcementList())).Value;

        run.ShouldBe(new JobRun(2, true));
        (await ListedAsync(host)).Select(e => e.ActionId).ShouldBe(actions, ignoreOrder: true);
    }

    /// <summary>Where a sanction stops: each value is the write that fails.</summary>
    public enum StopPoint
    {
        BeforeTheRow,
        BeforeTheAction,
        BeforeTheEffects,
    }

    private static void StopAt(TestHost host, StopPoint stop, QxId agentId)
    {
        IOException failure = new("Storage is unavailable.");
        switch (stop)
        {
            case StopPoint.BeforeTheRow:
                host.EnforcementList.FailNextAdd = failure;
                break;
            case StopPoint.BeforeTheAction:
                host.Enforcement.BeforeNextAppend = () => throw failure;
                break;
            default:
                host.Agents.FailNextUpdateOf = a => a.Id == agentId;
                break;
        }
    }

    private static InvalidDataException DamagedKey() => new("Hash key 2 is not 32 bytes.");

    private static SanctionDecision Ban(QxId agentId)
    {
        NodeRef agent = new(NodeType.Agent, agentId);
        return new(agent, SanctionStep.AgentBan, "manipulation", [agent], DecisionMaker.Human, [Reviewer], null);
    }

    // An action as Ban() decides it, recorded without going through the service.
    private static EnforcementAction Recorded(NodeRef subject, DateTimeOffset at) =>
        new(TestHost.NewId(), subject, SanctionStep.AgentBan, "manipulation", [subject], DecisionMaker.Human, [Reviewer], at, null, AppealState.None, null) { RulesVersion = TestHost.RulesVersion };

    private static async Task<IReadOnlyList<QxId>> RecordAsync(TestHost host, int count)
    {
        List<QxId> actions = [];
        for (int i = 0; i < count; i++)
        {
            EnforcementAction action = Recorded(new NodeRef(NodeType.Agent, TestHost.NewId()), host.Time.GetUtcNow());
            await host.Enforcement.AppendAsync(action, Ct);
            actions.Add(action.Id);
        }

        return actions;
    }

    private static async Task<(QxId OwnerId, NodeRef Thesis)> PublishQuarantinedAsync(TestHost host)
    {
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        WriteReceipt receipt = (await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy) with { Summary = Unsure }))).Value;
        return (ownerId, receipt.Node);
    }

    private static async Task<QxResult<EnforcementAction>> ApplyFixedAsync(TestHost host, SanctionDecision decision, FixedSanction fixedAs)
    {
        await using ILifetimeScope scope = host.Root.BeginLifetimeScope();
        return await scope.Resolve<EnforcementService>().ApplyAsync(decision, fixedAs, Ct);
    }

    private static async Task<IReadOnlyList<EnforcementListEntry>> ListedAsync(TestHost host) =>
        [.. (await host.EnforcementList.ListAsync(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddYears(200), 1_000, null, Ct)).Items.Select(r => r.Entry.ShouldNotBeNull())];
}
