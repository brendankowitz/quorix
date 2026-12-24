// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Microsoft.Extensions.Logging;
using Quorix.Application.Appeals;
using Quorix.Application.Enforcement;
using Quorix.Application.Features.Appeals;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Results;
using Quorix.Application.Tests.Fakes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Features;

/// <summary>The moderators' list of open appeals: what it shows to whom, that no appeal is missing from it, and that what is left behind shows nothing.</summary>
public sealed class OpenAppealTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAppealsFiledInAnotherOrderThanTheirSanctions_WhenTheListIsPaged_ThenTheOldestAppealIsFirstAndNamesTheOriginalAction()
    {
        // Arrange
        using TestHost host = new();
        List<EnforcementAction> sanctions = [];
        for (int i = 0; i < 3; i++)
        {
            sanctions.Add(await SuspendAsync(host));
        }

        List<(QxId, DateTimeOffset)> filed = [];
        foreach (EnforcementAction sanction in Enumerable.Reverse(sanctions))
        {
            host.Time.Advance(TimeSpan.FromHours(1));
            await AppealAsync(host, sanction);
            filed.Add((sanction.Id, host.Time.GetUtcNow()));
        }

        QxId moderator = TestHost.NewId();

        // Act
        OpenAppealPage first = await ListAsync(host, moderator, 2);
        OpenAppealPage second = await ListAsync(host, moderator, 2, first.NextCursor);
        QxResult<OpenAppealPage> foreign = await host.SendAsync(new ListOpenAppeals(TestHost.NewId(), 2, first.NextCursor));
        QxResult<OpenAppealPage> tooMany = await host.SendAsync(new ListOpenAppeals(moderator, 21, null));

        // Assert
        first.Appeals.Concat(second.Appeals).Select(a => (a.ActionId, a.AppealedAt)).ShouldBe(filed);
        first.Appeals[0].Sanction.ReasonCode.ShouldBe("spam");
        (first.Appeals.Count, second.NextCursor, first.Unreadable + second.Unreadable).ShouldBe((2, null, 0));
        foreign.Error!.Details.ShouldHaveSingleItem().Path.ShouldBe("cursor");
        tooMany.Error!.Details.ShouldHaveSingleItem().Path.ShouldBe("limit");
    }

    [Fact]
    public async Task GivenAppealsAModeratorOwnsOrTookPartIn_WhenEachReadsTheList_ThenTheirOwnAreLeftOutSilentlyAndTheOthersAreFlagged()
    {
        // Arrange
        CapturingLogger<ListOpenAppealsHandler> logger = new();
        using TestHost host = Host(logger);
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        QxId reviewer = TestHost.NewId();
        EnforcementAction onAgent = await SuspendAsync(host, agentId, reviewer);
        NodeRef owner = new(NodeType.Owner, ownerId);
        EnforcementAction onOwner = await host.ApplySanctionAsync(new SanctionDecision(owner, SanctionStep.OwnerBan, "fraud", [owner], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], null));
        await AppealAsync(host, onAgent);
        host.Time.Advance(TimeSpan.FromSeconds(1));
        await AppealAsync(host, onOwner);

        // Act
        OpenAppealPage own = await ListAsync(host, ownerId);
        OpenAppealPage reviewers = await ListAsync(host, reviewer);
        OpenAppealPage others = await ListAsync(host, TestHost.NewId());

        // Assert
        (own.Appeals.Count, own.Unreadable, own.NextCursor).ShouldBe((0, 0, null));
        reviewers.Appeals.Select(a => (a.ActionId, a.NeedsAnotherModerator)).ShouldBe([(onAgent.Id, true), (onOwner.Id, false)]);
        others.Appeals.Select(a => (a.ActionId, a.NeedsAnotherModerator)).ShouldBe([(onAgent.Id, false), (onOwner.Id, false)]);
        logger.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAListThatCannotBeWritten_WhenAnOwnerAppeals_ThenNoAppealIsRecordedAndTheRetryIsListed()
    {
        // Arrange
        HookedCheckpoints hooks = new();
        using TestHost host = Host(hooks: hooks);
        EnforcementAction sanction = await SuspendAsync(host);
        hooks.FailRecords = 1;

        // Act
        await Should.ThrowAsync<IOException>(() => AppealAsync(host, sanction));
        int recorded = host.Enforcement.All.Count;
        await AppealAsync(host, sanction);

        // Assert
        recorded.ShouldBe(1, "an appeal must never be recorded without its entry");
        (await ListAsync(host, TestHost.NewId())).Appeals.ShouldHaveSingleItem().ActionId.ShouldBe(sanction.Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenAnAppeal_WhenItsDecisionIsRecordedButTheEntryStays_ThenItIsNoLongerShownAndTheRetryRemovesIt(bool overturn)
    {
        // Arrange
        HookedCheckpoints hooks = new();
        using TestHost host = Host(hooks: hooks);
        EnforcementAction sanction = await SuspendAsync(host);
        await AppealAsync(host, sanction);
        DecideAppeal decision = new(TestHost.NewId(), sanction.Subject, sanction.Id, overturn);
        hooks.FailRecords = 1;

        // Act
        await Should.ThrowAsync<IOException>(() => host.SendAsync(decision));
        int left = await EntriesAsync(host);
        QxResult<EnforcementAction> retried = await host.SendAsync(decision);

        // Assert
        retried.Value.Appeal.ShouldBe(overturn ? AppealState.Overturned : AppealState.Upheld);
        (left, await EntriesAsync(host)).ShouldBe((1, 0));
    }

    [Fact]
    public async Task GivenAnEntryOfADecidedAppeal_WhenTheListIsRead_ThenItShowsNothingAndIsRemoved()
    {
        // Arrange
        using TestHost host = new();
        EnforcementAction sanction = await SuspendAsync(host);
        EnforcementAction appeal = await AppealAsync(host, sanction);
        (await host.SendAsync(new DecideAppeal(TestHost.NewId(), sanction.Subject, sanction.Id, Overturn: false))).IsSuccess.ShouldBeTrue();
        await AddEntryAsync(host, appeal.Id.ToString(), sanction.Subject.ToString());

        // Act
        OpenAppealPage page = await ListAsync(host, TestHost.NewId());

        // Assert
        (page.Appeals.Count, page.Unreadable, await EntriesAsync(host)).ShouldBe((0, 0, 0));
    }

    [Fact]
    public async Task GivenAnEntryWhoseAppealIsNotRecorded_WhenTheListIsRead_ThenItShowsNothingAndStays()
    {
        // Arrange: its request stopped halfway.
        using TestHost host = new();
        EnforcementAction sanction = await SuspendAsync(host);
        QxId appealId = QxId.Create(host.Time.GetUtcNow(), 1, 1);
        await AddEntryAsync(host, appealId.ToString(), sanction.Subject.ToString());
        host.Time.Advance(TimeSpan.FromDays(3));

        // Act
        OpenAppealPage before = await ListAsync(host, TestHost.NewId());
        await host.Enforcement.AppendAsync(sanction with { Id = appealId, Supersedes = sanction.Id, Appeal = AppealState.Requested }, Ct);
        OpenAppealPage repaired = await ListAsync(host, TestHost.NewId());

        // Assert
        (before.Appeals.Count, before.Unreadable).ShouldBe((0, 0));
        repaired.Appeals.ShouldHaveSingleItem().ActionId.ShouldBe(sanction.Id);
    }

    [Fact]
    public async Task GivenAnAppealReservedByARequestThatStoppedLongAgo_WhenTheOwnerAppealsAgain_ThenTheAppealThatIsRecordedIsListed()
    {
        // Arrange: the earlier request's entry has been removed since.
        using TestHost host = new();
        EnforcementAction sanction = await SuspendAsync(host);
        EnforcementAction reserved = sanction with { Id = QxId.Create(host.Time.GetUtcNow(), 1, 1), Supersedes = sanction.Id, Appeal = AppealState.Requested };
        host.Enforcement.ReserveOnly(reserved);

        // Act
        EnforcementAction recorded = await AppealAsync(host, sanction);

        // Assert
        recorded.Id.ShouldBe(reserved.Id);
        (await ListAsync(host, TestHost.NewId())).Appeals.ShouldHaveSingleItem().ActionId.ShouldBe(sanction.Id);
        (await EntriesAsync(host)).ShouldBe(1, "the request that lost takes its own entry back");
    }

    [Fact]
    public async Task GivenAReservedAppealThatWasRecordedButNotListed_WhenTheOwnerAppealsAgain_ThenItIsRefusedAndListed()
    {
        // Arrange: the second request records the first one's appeal, and stops before it lists it.
        HookedCheckpoints hooks = new() { PassRecords = 1, FailRecords = 1 };
        using TestHost host = Host(hooks: hooks);
        EnforcementAction sanction = await SuspendAsync(host);
        host.Enforcement.ReserveOnly(sanction with { Id = QxId.Create(host.Time.GetUtcNow(), 1, 1), Supersedes = sanction.Id, Appeal = AppealState.Requested });
        await Should.ThrowAsync<IOException>(() => AppealAsync(host, sanction));
        int unlisted = (await ListAsync(host, TestHost.NewId())).Appeals.Count;

        // Act
        await using ILifetimeScope scope = host.Root.BeginLifetimeScope();
        QxResult<EnforcementAction> again = await scope.Resolve<EnforcementService>().RequestAppealAsync(sanction.Subject, sanction.Id, Ct);

        // Assert
        (unlisted, again.Error!.Code).ShouldBe((0, QxErrorCodes.Conflict));
        (await ListAsync(host, TestHost.NewId())).Appeals.ShouldHaveSingleItem().ActionId.ShouldBe(sanction.Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenAnAppealWhoseSanctionIsMissing_WhenTheListIsReadOrRebuilt_ThenItIsCountedAndKept(bool named)
    {
        // Arrange
        using TestHost host = new();
        NodeRef agent = new(NodeType.Agent, (await host.SeedAgentAsync()).AgentId);
        DateTimeOffset now = host.Time.GetUtcNow();
        EnforcementAction orphan = new(TestHost.NewId(), agent, SanctionStep.Suspension, "spam", [agent], DecisionMaker.Human, [TestHost.NewId()], now, now.AddDays(3), AppealState.Requested, named ? TestHost.NewId() : null);
        await host.Enforcement.AppendAsync(orphan, Ct);

        // Act
        JobRun rebuilt = (await host.SendAsync(new RebuildOpenAppeals())).Value;
        OpenAppealPage page = await ListAsync(host, TestHost.NewId());

        // Assert
        rebuilt.ShouldBe(new JobRun(1, true));
        (page.Appeals.Count, page.Unreadable, await EntriesAsync(host)).ShouldBe((0, 1, 1));
    }

    [Fact]
    public async Task GivenAnAppealThatDoesNotNameTheJudgedVersion_WhenTheModeratorFiledThatVersion_ThenItIsLeftOut()
    {
        // Arrange: version 5 of 40 was filed under the moderator's account; only the sanction names it, and the newest versions alone do not reach it.
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        QxId moderator = TestHost.NewId();
        QxId thesisId = (await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(await host.SeedStrategyAsync(agentId, ownerId))))).Value.Node.Id;
        Thesis first = (await host.Theses.GetAsync(thesisId, 1, Ct))!;
        for (int version = 2; version <= 40; version++)
        {
            await host.Theses.PublishAsync(first with { Version = version, OwnerId = version == 5 ? moderator : first.OwnerId }, ContentHash.Of(BitConverter.GetBytes(version)), Ct);
        }

        NodeRef thesis = new(NodeType.Thesis, thesisId);
        DateTimeOffset now = host.Time.GetUtcNow();
        EnforcementAction sanction = new(TestHost.NewId(), thesis, SanctionStep.ContentQuarantine, "spam", [thesis], DecisionMaker.Automated, [], now, now.AddDays(3), AppealState.None, null) { SubjectVersion = 5 };
        EnforcementAction appeal = sanction with { Id = TestHost.NewId(), Appeal = AppealState.Requested, Supersedes = sanction.Id, SubjectVersion = null };
        await host.Enforcement.AppendAsync(sanction, Ct);
        await host.Enforcement.AppendSuccessorAsync(appeal, Ct);
        await AddEntryAsync(host, appeal.Id.ToString(), thesis.ToString());

        // Act
        OpenAppealPage own = await ListAsync(host, moderator);
        OpenAppealPage others = await ListAsync(host, TestHost.NewId());

        // Assert
        (own.Appeals.Count, own.Unreadable).ShouldBe((0, 0));
        others.Appeals.ShouldHaveSingleItem().ActionId.ShouldBe(sanction.Id);
    }

    [Fact]
    public async Task GivenAnAppealedQuarantineThatWasWithdrawn_WhenTheListIsReadOrRebuilt_ThenItIsNotShown()
    {
        // Arrange: the withdrawal copies the state "requested", but nobody can decide it.
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();
        NodeRef agent = new(NodeType.Agent, agentId);
        EnforcementAction quarantine = new(TestHost.NewId(), agent, SanctionStep.ContentQuarantine, "spam", [agent], DecisionMaker.Automated, [], host.Time.GetUtcNow(), host.Time.GetUtcNow().AddDays(3), AppealState.None, null);
        await host.Enforcement.AppendAsync(quarantine, Ct);
        await AppealAsync(host, quarantine);
        host.Time.Advance(TimeSpan.FromHours(1));
        await using (ILifetimeScope scope = host.Root.BeginLifetimeScope())
        {
            await scope.Resolve<EnforcementService>().WithdrawAsync(agent, quarantine.Id, Ct);
        }

        // Act
        OpenAppealPage page = await ListAsync(host, TestHost.NewId());
        JobRun rebuilt = (await host.SendAsync(new RebuildOpenAppeals())).Value;

        // Assert
        page.Appeals.ShouldBeEmpty();
        (rebuilt, await EntriesAsync(host)).ShouldBe((new JobRun(0, true), 0));
    }

    [Fact]
    public async Task GivenRecordsThatCannotBeRead_WhenTheListIsRead_ThenTheyAreCountedAndTheRestIsShownButTheirOwnerIsToldNothing()
    {
        // Arrange
        CapturingLogger<ListOpenAppealsHandler> logger = new();
        using TestHost host = Host(logger);
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        EnforcementAction damaged = await AppealAsync(host, await SuspendAsync(host, agentId));
        EnforcementAction sound = await SuspendAsync(host);
        await AppealAsync(host, sound);
        host.Enforcement.DamagedListOf = damaged.Subject;

        // Act
        OpenAppealPage own = await ListAsync(host, ownerId);
        int logged = logger.Entries.Count;
        await AddEntryAsync(host, "zz-malformed", "not a node");
        OpenAppealPage page = await ListAsync(host, TestHost.NewId());

        // Assert
        (own.Appeals.Count, own.Unreadable, logged).ShouldBe((1, 0, 0));
        page.Appeals.ShouldHaveSingleItem().ActionId.ShouldBe(sound.Id);
        page.Unreadable.ShouldBe(2);
        logger.Entries.ShouldAllBe(e => e.Level == LogLevel.Warning && e.EventId.Id == 3109);
        logger.Entries.Select(e => e.Message).ShouldContain(m => m.Contains($"{damaged.Id} is left out") && m.Contains(nameof(InvalidDataException)));
        logger.Exceptions.ShouldBeEmpty("an exception's message can hold agent text");
        (await EntriesAsync(host)).ShouldBe(3, "nothing that does not read is removed");
    }

    [Fact]
    public async Task GivenStorageThatIsAway_WhenTheListIsRead_ThenTheRequestFails()
    {
        // Arrange
        using TestHost host = new();
        EnforcementAction appeal = await AppealAsync(host, await SuspendAsync(host));
        host.Enforcement.FailListOf = appeal.Subject;

        // Act, Assert
        await Should.ThrowAsync<IOException>(() => ListAsync(host, TestHost.NewId()));
    }

    [Fact]
    public async Task GivenAppealsFiledBeforeTheList_WhenTheRebuildRunsTwice_ThenEachOpenOneIsListedOnce()
    {
        // Arrange: one open, one decided, one whose history does not read, and a row that does not read.
        CapturingLogger<RebuildOpenAppealsHandler> logger = new();
        using TestHost host = new(b => b.RegisterInstance(logger).As<ILogger<RebuildOpenAppealsHandler>>());
        EnforcementAction open = await SuspendAsync(host);
        await AppealAsync(host, open);
        EnforcementAction decided = await SuspendAsync(host);
        await host.OverturnAsync(decided);
        EnforcementAction unreadable = await AppealAsync(host, await SuspendAsync(host));
        EnforcementAction damagedRow = await SuspendAsync(host);
        await ClearEntriesAsync(host);
        host.Enforcement.DamagedListOf = unreadable.Subject;
        host.Enforcement.DamagedAction = damagedRow.Id;
        host.Enforcement.ListAllPageCap = 2;

        // Act
        JobRun first = (await host.SendAsync(new RebuildOpenAppeals())).Value;
        JobRun second = (await host.SendAsync(new RebuildOpenAppeals())).Value;

        // Assert
        (first, second).ShouldBe((new JobRun(2, true), new JobRun(2, true)));
        (await EntriesAsync(host)).ShouldBe(2);
        OpenAppealPage page = await ListAsync(host, TestHost.NewId());
        page.Appeals.ShouldHaveSingleItem().ActionId.ShouldBe(open.Id);
        page.Unreadable.ShouldBe(1, "it is shown once its history is repaired");
        logger.Entries.Count.ShouldBe(2);
        logger.Entries.ShouldAllBe(e => e.Level == LogLevel.Error && e.EventId.Id == 3160 && e.Message.Contains(damagedRow.Id.ToString()));
    }

    [Fact]
    public async Task GivenAnEntryThatCannotBeWritten_WhenTheRebuildRuns_ThenItStopsAndTheNextRunReadsThatPageAgain()
    {
        // Arrange: each page holds one action; the failure is of the kind an unreadable item throws, but it comes from the write.
        HookedCheckpoints hooks = new();
        using TestHost host = Host(hooks: hooks);
        await AppealAsync(host, await SuspendAsync(host));
        await ClearEntriesAsync(host);
        host.Enforcement.ListAllPageCap = 1;
        hooks.FailRecords = 1;
        hooks.Failure = () => new InvalidOperationException("The table refused the row.");

        // Act
        await Should.ThrowAsync<InvalidOperationException>(() => host.SendAsync(new RebuildOpenAppeals()));
        string? position = (await host.Checkpoints.GetAsync(RebuildOpenAppealsHandler.Job, Ct))?.Value;
        JobRun next = (await host.SendAsync(new RebuildOpenAppeals())).Value;

        // Assert
        position.ShouldBe("1", "the page before it was finished");
        (next, await EntriesAsync(host)).ShouldBe((new JobRun(1, true), 1));
    }

    [Fact]
    public async Task GivenAnOwnerWhoCancelsOnceTheEntryIsWritten_WhenTheyAppeal_ThenTheAppealIsRecordedAndNoEntryIsAbandoned()
    {
        // Arrange
        using CancellationTokenSource caller = new();
        HookedCheckpoints hooks = new() { AfterRecord = caller.Cancel };
        using TestHost host = Host(hooks: hooks);
        EnforcementAction sanction = await SuspendAsync(host);

        // Act
        await using ILifetimeScope scope = host.Root.BeginLifetimeScope();
        QxResult<EnforcementAction> appealed = await scope.Resolve<EnforcementService>().RequestAppealAsync(sanction.Subject, sanction.Id, caller.Token);

        // Assert
        (caller.IsCancellationRequested, appealed.IsSuccess).ShouldBe((true, true));
        (await ListAsync(host, TestHost.NewId())).Appeals.ShouldHaveSingleItem().ActionId.ShouldBe(sanction.Id);
    }

    [Fact]
    public async Task GivenStorageThatHangsOnceTheEntryIsWritten_WhenAnOwnerAppeals_ThenTheRequestEndsAndTheRetryIsListed()
    {
        // Arrange
        HookedCheckpoints hooks = new();
        using TestHost host = Host(hooks: hooks);
        EnforcementAction sanction = await SuspendAsync(host);
        hooks.AfterRecord = () => host.Time.Advance(EnforcementService.AppealCompletionLimit);

        // Act
        await Should.ThrowAsync<TimeoutException>(() => AppealAsync(host, sanction));
        int recorded = host.Enforcement.All.Count;
        hooks.AfterRecord = null;
        await AppealAsync(host, sanction);

        // Assert
        recorded.ShouldBe(1);
        (await ListAsync(host, TestHost.NewId())).Appeals.ShouldHaveSingleItem().ActionId.ShouldBe(sanction.Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenAnAppealedQuarantine_WhenAnotherWriteTookThePlaceOfItsText_ThenItIsNotOfferedButKept(bool stored)
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        QxId thesisId = (await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(await host.SeedStrategyAsync(agentId, ownerId))))).Value.Node.Id;
        ContentHash held = stored ? (await host.Theses.GetHashAsync(thesisId, 1, Ct))!.Value : ContentHash.Of("loser"u8);
        NodeRef thesis = new(NodeType.Thesis, thesisId);
        DateTimeOffset now = host.Time.GetUtcNow();
        EnforcementAction quarantine = new(TestHost.NewId(), thesis, SanctionStep.ContentQuarantine, "spam", [thesis], DecisionMaker.Automated, [], now, now.AddDays(3), AppealState.None, null) { SubjectVersion = 1, SubjectHash = held };
        await host.Enforcement.AppendAsync(quarantine, Ct);
        await AppealAsync(host, quarantine);

        // Act
        OpenAppealPage page = await ListAsync(host, TestHost.NewId());

        // Assert
        (page.Appeals.Count, page.Unreadable, await EntriesAsync(host)).ShouldBe((stored ? 1 : 0, 0, 1));
    }

    [Fact]
    public async Task GivenAnAppealThatItsHistoryLacks_WhenTheRebuildRunsAndTheHistoryIsRepaired_ThenItIsListed()
    {
        // Arrange
        using TestHost host = new();
        EnforcementAction sanction = await SuspendAsync(host);
        await AppealAsync(host, sanction);
        await ClearEntriesAsync(host);
        host.Enforcement.HideSuccessors = true;

        // Act
        JobRun rebuilt = (await host.SendAsync(new RebuildOpenAppeals())).Value;
        OpenAppealPage before = await ListAsync(host, TestHost.NewId());
        host.Enforcement.HideSuccessors = false;
        OpenAppealPage repaired = await ListAsync(host, TestHost.NewId());

        // Assert
        rebuilt.ShouldBe(new JobRun(1, true));
        before.Appeals.ShouldBeEmpty();
        repaired.Appeals.ShouldHaveSingleItem().ActionId.ShouldBe(sanction.Id);
    }

    private static TestHost Host(CapturingLogger<ListOpenAppealsHandler>? logger = null, HookedCheckpoints? hooks = null) => new(b =>
    {
        if (logger is not null)
        {
            b.RegisterInstance(logger).As<ILogger<ListOpenAppealsHandler>>();
        }

        if (hooks is not null)
        {
            b.RegisterDecorator<IJobCheckpointStore>((_, _, inner) => hooks.Over(inner));
        }
    });

    private static async Task<EnforcementAction> SuspendAsync(TestHost host, QxId? agentId = null, QxId? moderator = null)
    {
        NodeRef agent = new(NodeType.Agent, agentId ?? (await host.SeedAgentAsync()).AgentId);
        return await host.ApplySanctionAsync(new SanctionDecision(agent, SanctionStep.Suspension, "spam", [agent], DecisionMaker.Human, [moderator ?? TestHost.NewId()], TimeSpan.FromDays(30)));
    }

    private static async Task<EnforcementAction> AppealAsync(TestHost host, EnforcementAction sanction)
    {
        await using ILifetimeScope scope = host.Root.BeginLifetimeScope();
        QxResult<EnforcementAction> appealed = await scope.Resolve<EnforcementService>().RequestAppealAsync(sanction.Subject, sanction.Id, Ct);
        appealed.IsSuccess.ShouldBeTrue(appealed.Error?.ToString());
        return appealed.Value;
    }

    private static async Task<OpenAppealPage> ListAsync(TestHost host, QxId moderator, int limit = 20, string? cursor = null)
    {
        QxResult<OpenAppealPage> page = await host.SendAsync(new ListOpenAppeals(moderator, limit, cursor));
        page.IsSuccess.ShouldBeTrue(page.Error?.ToString());
        return page.Value;
    }

    private static Task<VersionToken> AddEntryAsync(TestHost host, string key, string value) => host.Checkpoints.RecordObligationAsync(OpenAppeals.Job, new JobObligation(key, value), Ct);

    private static async Task<int> EntriesAsync(TestHost host) => (await host.Checkpoints.ListObligationsAsync(OpenAppeals.Job, 100, null, Ct)).Items.Count;

    // As if every appeal so far had been filed before the list existed.
    private static async Task ClearEntriesAsync(TestHost host)
    {
        foreach (Versioned<JobObligation> entry in (await host.Checkpoints.ListObligationsAsync(OpenAppeals.Job, 100, null, Ct)).Items)
        {
            await host.Checkpoints.SettleObligationAsync(OpenAppeals.Job, entry.Value.Key, entry.Version, Ct);
        }
    }

    /// <summary>Fails the next writes of an obligation.</summary>
    private sealed class HookedCheckpoints : IJobCheckpointStore
    {
        private IJobCheckpointStore _inner = null!;

        /// <summary>How many writes pass before <see cref="FailRecords"/> counts.</summary>
        public int PassRecords { get; set; }

        public int FailRecords { get; set; }

        /// <summary>Runs after each write of an obligation.</summary>
        public Action? AfterRecord { get; set; }

        public Func<Exception> Failure { get; set; } = () => new IOException("Storage is away.");

        public HookedCheckpoints Over(IJobCheckpointStore inner)
        {
            _inner = inner;
            return this;
        }

        public Task<Versioned<string?>?> GetAsync(string job, CancellationToken cancellationToken) => _inner.GetAsync(job, cancellationToken);

        public Task<ConditionalWriteResult> SaveAsync(string job, string? position, VersionToken? expected, CancellationToken cancellationToken) =>
            _inner.SaveAsync(job, position, expected, cancellationToken);

        public async Task<VersionToken> RecordObligationAsync(string job, JobObligation obligation, CancellationToken cancellationToken)
        {
            if (PassRecords-- <= 0 && FailRecords-- > 0)
            {
                throw Failure();
            }

            VersionToken version = await _inner.RecordObligationAsync(job, obligation, cancellationToken);
            AfterRecord?.Invoke();
            return version;
        }

        public Task<Page<Versioned<JobObligation>>> ListObligationsAsync(string job, int limit, string? continuationToken, CancellationToken cancellationToken) =>
            _inner.ListObligationsAsync(job, limit, continuationToken, cancellationToken);

        public Task<bool> SettleObligationAsync(string job, string key, VersionToken expected, CancellationToken cancellationToken) =>
            _inner.SettleObligationAsync(job, key, expected, cancellationToken);
    }
}
