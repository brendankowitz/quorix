// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Diagnostics;
using System.Globalization;
using Azure;
using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Stores;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.DataLayer.Testing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.DataLayer.AzureStorage.Tests;

/// <summary>Derived attestation rows that were lost or damaged: writes are refused, and the recount computes them again from the insert-only reports.</summary>
public sealed class AzureAttestationRepairTests(AzuriteFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenEveryDerivedRowLostOrWrong_WhenTheClaimIsRecounted_ThenTheCountsAreRight()
    {
        // Arrange: more owners than one transaction corrects, one report withdrawn, and a count for an owner that has none.
        const int Owners = 105;
        AzureAttestationStore store = new(fixture.Tables);
        QxId claim = Samples.NewId();
        DateTimeOffset at = new(2026, 9, 30, 21, 0, 0, TimeSpan.Zero);
        List<QxId> agents = [];
        for (int i = 0; i < Owners; i++)
        {
            QxId agent = Samples.NewId();
            agents.Add(agent);
            AttestedReport report = new(i == 0 ? AttestationStance.Dispute : AttestationStance.Confirm, new MetricValue(1), null, at, null, null, AttestationSourceKind.Other, "source", at);
            (await store.TryAddAsync(new Attestation(claim, new VersionRef(Samples.NewId(), 1), agent, Samples.NewId(), report, at, "salt"), true, 1, Ct)).ShouldBe(AttestationWrite.Written);
        }

        (await store.TryWithdrawAsync(claim, agents[1], at, "salt", Ct)).ShouldBe(AttestationWrite.Written);
        AttestationCounts right = await store.GetCountsAsync(claim, Ct);
        foreach (TableEntity row in await RowsAsync(claim, "~"))
        {
            await fixture.Tables.Attestations.DeleteEntityAsync(row.PartitionKey, row.RowKey, ETag.All, Ct);
        }

        await fixture.Tables.Attestations.AddEntityAsync(new TableEntity(claim.ToString(), $"~o:{Samples.NewId()}") { ["c"] = 4, ["d"] = 0 }, Ct);

        // Act: the last agent is banned by now.
        bool recounted = await store.RecountAsync(claim, (agent, _, _) => Task.FromResult((agent != agents[^1], 2L)), Ct);

        // Assert
        recounted.ShouldBeTrue();
        right.ShouldBe(new AttestationCounts(Owners - 2, 1, Owners, false));
        (await store.GetCountsAsync(claim, Ct)).ShouldBe(right with { Confirm = right.Confirm - 1 });
        (await RowsAsync(claim, "~o:")).Count.ShouldBe(Owners - 2);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenAClosedClaimWhoseCountsWereLost_WhenAnAgentReports_ThenItStaysClosed(bool attested)
    {
        // Arrange
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        QxId claim = attested ? report.ClaimId : Samples.NewId();
        (await store.CloseAsync(claim, Ct)).ShouldBe(attested);
        Attestation late = report with { ClaimId = claim, AgentId = Samples.NewId() };
        await fixture.Tables.Attestations.DeleteEntityAsync(claim.ToString(), "~n", ETag.All, Ct);

        // Act: refused at once, and after the recount.
        AttestationWrite lost = await store.TryAddAsync(late, true, 0, Ct);
        bool recounted = await store.RecountAsync(claim, NeverAsked, Ct);
        AttestationWrite repaired = await store.TryAddAsync(late, true, 0, Ct);

        // Assert
        (lost, repaired).ShouldBe((AttestationWrite.Closed, AttestationWrite.Closed));
        recounted.ShouldBeTrue();
        (await store.GetCountsAsync(claim, Ct)).ShouldBe(new AttestationCounts(attested ? 1 : 0, 0, attested ? 1 : 0, true));
    }

    [Theory]
    [InlineData("counts lost")]
    [InlineData("counts unreadable")]
    [InlineData("counts of no report")]
    [InlineData("unfinished")]
    public async Task GivenAnAttestedClaimWithDamagedCounts_WhenItIsClosed_ThenItIsClosedAtOnceAndSaysThereIsAReport(string damage)
    {
        // Arrange
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        await DamageAsync(report, damage);

        // Act: applied twice, as a verdict can be.
        bool any = await store.CloseAsync(report.ClaimId, Ct);
        bool again = await store.CloseAsync(report.ClaimId, Ct);

        // Assert: closing repairs nothing; the recount does, and the closure survives it.
        (any, again).ShouldBe((true, true), "the caller scores the reports only when there are any");
        (await store.TryAddAsync(report with { AgentId = Samples.NewId() }, true, 0, Ct)).ShouldBe(AttestationWrite.Closed);
        await Should.ThrowAsync<DamagedAttestationsException>(() => store.DecideAsync(report.ClaimId, Samples.NewId(), true, 1, Ct));
        await Should.ThrowAsync<DamagedAttestationsException>(() => store.TryWithdrawAsync(report.ClaimId, report.AgentId, report.AttestedAt, "s", Ct));
        (await store.RecountAsync(report.ClaimId, NeverAsked, Ct)).ShouldBeTrue();
        (await store.GetCountsAsync(report.ClaimId, Ct)).ShouldBe(new AttestationCounts(1, 0, 1, true));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenAClaimWhoseCountsAndHistoryAreGone_WhenItIsClosed_ThenOnlyAStateStoredWithAReportSaysThereWasOne(bool reported)
    {
        // Arrange: a ban leaves a state too, of a decision alone, which shows no report.
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        QxId claim = reported ? report.ClaimId : Samples.NewId();
        await store.DecideAsync(claim, Samples.NewId(), false, 1, Ct);
        if (reported)
        {
            await fixture.Tables.Attestations.DeleteEntityAsync(claim.ToString(), report.AgentId.ToString(), ETag.All, Ct);
        }

        await fixture.Tables.Attestations.DeleteEntityAsync(claim.ToString(), "~n", ETag.All, Ct);

        // Act
        bool any = await store.CloseAsync(claim, Ct);

        // Assert: the walk this starts finds the report as one that cannot be read, so the scoring stays owed.
        any.ShouldBe(reported);
        (await store.ListAsync(claim, 10, null, Ct)).Items.Count.ShouldBe(reported ? 1 : 0);
    }

    [Fact]
    public async Task GivenAClosureStoredAfterAReportReadTheClaim_WhenTheReportIsStored_ThenItIsRefused()
    {
        // Arrange: no counts row, so the report's transaction has none to be conditional on.
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = (await ReportedAsync(store)) with { ClaimId = Samples.NewId() };
        AzureAttestationStore raced = RacedStore(async () => await store.CloseAsync(report.ClaimId, Ct));

        // Act
        AttestationWrite written = await raced.TryAddAsync(report, true, 0, Ct);

        // Assert
        written.ShouldBe(AttestationWrite.Closed);
        (await store.GetCountsAsync(report.ClaimId, Ct)).ShouldBe(new AttestationCounts(0, 0, 0, true));
    }

    [Theory]
    [InlineData("withdraw", "state lost", true)]
    [InlineData("withdraw", "tally lost")]
    [InlineData("withdraw", "counts lost")]
    [InlineData("withdraw", "stance wrong")]
    [InlineData("withdraw", "owner wrong")]
    [InlineData("withdraw", "tally over the reports")]
    [InlineData("withdraw", "tally past any count")]
    [InlineData("withdraw", "tally leaving no report for the other owner")]
    [InlineData("withdraw", "tally on no side")]
    [InlineData("withdraw", "rows of 100000000")]
    [InlineData("withdraw", "rows of 1000000000")]
    [InlineData("withdraw", "owners over the reports")]
    [InlineData("withdraw", "counts of no report")]
    [InlineData("withdraw", "owner unreadable")]
    [InlineData("withdraw", "stance unknown")]
    [InlineData("withdraw", "decision unreadable", true)]
    [InlineData("withdraw", "tally unreadable")]
    [InlineData("withdraw", "counts unreadable")]
    [InlineData("withdraw", "closed only in the counts")]
    [InlineData("withdraw", "unfinished")]
    [InlineData("correct", "state lost", true)]
    [InlineData("correct", "counts lost")]
    [InlineData("correct", "counts past any count")]
    [InlineData("correct", "counts below zero")]
    [InlineData("correct", "closed only in the counts")]
    [InlineData("correct", "unfinished")]
    [InlineData("decide", "state lost", true)]
    [InlineData("decide", "counts lost")]
    [InlineData("decide", "closed only in the counts")]
    [InlineData("decide", "unfinished")]
    [InlineData("decide as before", "counts lost")]
    [InlineData("decide as before", "unfinished")]
    [InlineData("decide another first", "counts lost")]
    [InlineData("decide another first", "counts of no report")]
    [InlineData("decide another first", "unfinished")]
    [InlineData("report", "counts lost")]
    [InlineData("report", "counts of no report")]
    [InlineData("report", "counts unreadable")]
    [InlineData("report", "closed only in the counts")]
    [InlineData("report", "unfinished")]
    public async Task GivenADamagedDerivedRow_WhenTheClaimIsWritten_ThenNothingIsStoredUntilTheRebuildRepairedIt(string change, string damage, bool decisionLost = false)
    {
        // Arrange: two agents of one owner and one of another confirm; the first agent's rows are the ones damaged.
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        await AlsoReportedAsync(store, report with { AgentId = Samples.NewId() });
        await AlsoReportedAsync(store, report with { AgentId = Samples.NewId(), OwnerId = Samples.NewId() });
        List<TableEntity> right = await RowsAsync(report.ClaimId);
        await DamageAsync(report, damage);
        List<TableEntity> damaged = await RowsAsync(report.ClaimId);

        // Act
        DamagedAttestationsException refusal = await Should.ThrowAsync<DamagedAttestationsException>(() => ChangeAsync(store, report, change));
        List<TableEntity> refused = await RowsAsync(report.ClaimId);
        List<QxId?> asked = [];
        bool recounted = await store.RecountAsync(
            report.ClaimId,
            (agent, owner, _) =>
            {
                agent.ShouldBe(report.AgentId);
                asked.Add(owner);
                return Task.FromResult((true, 0L));
            },
            Ct);
        List<TableEntity> repaired = await RowsAsync(report.ClaimId);
        await ChangeAsync(store, report, change);

        // Assert
        refusal.Message.ShouldContain(report.ClaimId.ToString());
        refusal.Message.ShouldContain("aggregates-rebuild");
        refused.Select(r => (r.RowKey, r.ETag)).ShouldBe(damaged.Select(r => (r.RowKey, r.ETag)), "nothing was written");
        recounted.ShouldBeTrue();
        repaired.Select(r => r.RowKey).ShouldBe(right.Select(r => r.RowKey));
        repaired.Zip(right).ShouldAllBe(r => TableOperations.SameContent(r.First, r.Second));
        asked.ShouldBe(decisionLost ? [report.OwnerId] : [], "a decision that reads is kept, and one that was lost is taken from the standing");
        await ShouldTallyAsync(report, change is "withdraw" or "decide" ? 1 : 2);
        (await store.GetCountsAsync(report.ClaimId, Ct)).ShouldBe(change == "report" ? new AttestationCounts(3, 0, 4, false) : new AttestationCounts(2, 0, 3, false));
    }

    [Fact]
    public async Task GivenDamagedCounts_WhenAStoredRecordIsSentAgain_ThenItIsAnsweredAsStored()
    {
        // Arrange
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        AttestationCorrection correction = new(report.Report, report.AttestedAt, "s1");
        await store.TryCorrectAsync(report.ClaimId, report.AgentId, 1, correction, Ct);
        await store.TryWithdrawAsync(report.ClaimId, report.AgentId, report.AttestedAt, "s2", Ct);
        await DamageAsync(report, "counts lost");

        // Act
        AttestationWrite reported = await store.TryAddAsync(report, true, 0, Ct);
        AttestationWrite corrected = await store.TryCorrectAsync(report.ClaimId, report.AgentId, 1, correction, Ct);
        AttestationWrite withdrawn = await store.TryWithdrawAsync(report.ClaimId, report.AgentId, report.AttestedAt, "s2", Ct);

        // Assert
        (reported, corrected, withdrawn).ShouldBe((AttestationWrite.AlreadyExists, AttestationWrite.AlreadyExists, AttestationWrite.AlreadyExists));
    }

    [Fact]
    public async Task GivenABanDecidedBeforeTheReportWhoseStateWasLost_WhenTheReportArrives_ThenItIsRefusedUntilTheRecountAndNeverCounts()
    {
        // Arrange: the claim is listed for the agent, which is banned at generation 2 before its report lands.
        AzureAttestationStore store = new(fixture.Tables);
        Attestation other = await ReportedAsync(store);
        Attestation late = other with { AgentId = Samples.NewId(), OwnerId = Samples.NewId() };
        await store.DecideAsync(late.ClaimId, late.AgentId, false, 2, Ct);
        await DamageAsync(late, "state lost");

        // Act: a decision and the report, both from the standing before the ban.
        await Should.ThrowAsync<DamagedAttestationsException>(() => store.DecideAsync(late.ClaimId, late.AgentId, true, 1, Ct));
        await Should.ThrowAsync<DamagedAttestationsException>(() => store.TryAddAsync(late, true, 1, Ct));
        bool recounted = await store.RecountAsync(late.ClaimId, (_, _, _) => Task.FromResult((false, 2L)), Ct);
        AttestationWrite older = await store.TryAddAsync(late, true, 1, Ct);
        AttestationWrite written = await store.TryAddAsync(late, false, 2, Ct);

        // Assert
        recounted.ShouldBeTrue();
        (older, written).ShouldBe((AttestationWrite.Outdated, AttestationWrite.Written));
        (await store.GetCountsAsync(late.ClaimId, Ct)).ShouldBe(new AttestationCounts(1, 0, 2, false));
    }

    [Fact]
    public async Task GivenABanDecidedBeforeTheReportWhoseMarkerWasLost_WhenTheClaimIsRecounted_ThenAStateLostLaterStillRefusesTheReport()
    {
        // Arrange: the agent is banned at generation 2 before its report lands; then the row that remembers it is lost.
        AzureAttestationStore store = new(fixture.Tables);
        Attestation other = await ReportedAsync(store);
        Attestation late = other with { AgentId = Samples.NewId(), OwnerId = Samples.NewId() };
        await store.DecideAsync(late.ClaimId, late.AgentId, false, 2, Ct);
        List<TableEntity> before = await RowsAsync(late.ClaimId);
        await fixture.Tables.Attestations.DeleteEntityAsync(late.ClaimId.ToString(), $"~d:{late.AgentId}", ETag.All, Ct);

        // Act: the claim is recounted, then the state is lost too, and a report from before the ban arrives.
        bool recounted = await store.RecountAsync(late.ClaimId, NeverAsked, Ct);
        List<TableEntity> after = await RowsAsync(late.ClaimId);
        await DamageAsync(late, "state lost");

        // Assert
        recounted.ShouldBeTrue();
        after.Select(r => r.RowKey).ShouldBe(before.Select(r => r.RowKey));
        (await RowsAsync(late.ClaimId, "~d:")).ShouldHaveSingleItem().RowKey.ShouldBe($"~d:{late.AgentId}");
        await Should.ThrowAsync<DamagedAttestationsException>(() => store.TryAddAsync(late, true, 1, Ct));
        (await store.GetCountsAsync(late.ClaimId, Ct)).ShouldBe(new AttestationCounts(1, 0, 1, false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenABannedAgentsLostState_WhenAnOlderDecisionArrives_ThenItNeverCountsTheReport(bool stopped)
    {
        // Arrange: banned at generation 2, then the state is lost; the recount can also be stopped after its first batch.
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        await store.DecideAsync(report.ClaimId, report.AgentId, false, 2, Ct);
        await AddFalseTalliesAsync(report.ClaimId);
        await DamageAsync(report, "state lost");
        Func<QxId, QxId?, CancellationToken, Task<(bool, long)>> banned = (_, _, _) => Task.FromResult((false, 2L));

        // Act: a decision read before the ban arrives before, in the middle of and after the repair.
        await Should.ThrowAsync<DamagedAttestationsException>(() => store.DecideAsync(report.ClaimId, report.AgentId, true, 1, Ct));
        if (stopped)
        {
            await Should.ThrowAsync<StoppedException>(() => new AzureAttestationStore(StopAt(transaction: 2).Tables(fixture)).RecountAsync(report.ClaimId, banned, Ct));
            await Should.ThrowAsync<DamagedAttestationsException>(() => store.DecideAsync(report.ClaimId, report.AgentId, true, 1, Ct));
        }

        (await store.RecountAsync(report.ClaimId, banned, Ct)).ShouldBeTrue();
        AttesterState? after = await store.DecideAsync(report.ClaimId, report.AgentId, true, 1, Ct);

        // Assert
        after.ShouldBe(new AttesterState(report.OwnerId, AttestationStance.Confirm, false, 2, false));
        (await store.GetCountsAsync(report.ClaimId, Ct)).ShouldBe(new AttestationCounts(0, 0, 1, false));
        (await TalliesAsync(report.ClaimId)).ShouldBe(0);
    }

    [Fact]
    public async Task GivenAReportThatLandsBetweenTheReadsOfADecision_WhenItIsDecided_ThenItReadsAgainAndNotTheWholeClaim()
    {
        // Arrange: the report lands after the state row was read as absent, before the agent's history is.
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = (await ReportedAsync(store)) with { ClaimId = Samples.NewId() };
        RequestProbe probe = new(
            (url, _) => url.Contains($"ge '{report.AgentId}'", StringComparison.Ordinal),
            async () => await AlsoReportedAsync(store, report));

        // Act
        AttesterState? decided = await new AzureAttestationStore(probe.Tables(fixture)).DecideAsync(report.ClaimId, report.AgentId, false, 1, Ct);

        // Assert
        probe.Ran.ShouldBeTrue();
        probe.ClaimScans.ShouldBe(0);
        decided.ShouldBe(new AttesterState(report.OwnerId, AttestationStance.Confirm, false, 1, false));
        await ShouldTallyAsync(report, 0);
        (await store.GetCountsAsync(report.ClaimId, Ct)).ShouldBe(new AttestationCounts(0, 0, 1, false));
    }

    [Theory]
    [InlineData("nothing", 1)]
    [InlineData("a withdrawal read before", 1)]
    [InlineData("a report", 1)]
    [InlineData("a closure", 1)]
    public async Task GivenARecountOfSeveralSteps_WhenAnotherWriteComesBetween_ThenTheAttestersAreReadOnce(string between, int scans)
    {
        // Arrange: 250 tallies of owners that have no report take several steps to remove; one report counts and one does not. A
        // write between two batches is refused, also one that read the claim before the first and moves no total; a
        // closure never is.
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        Attestation uncounted = report with { AgentId = Samples.NewId(), OwnerId = Samples.NewId() };
        (await store.TryAddAsync(uncounted, false, 0, Ct)).ShouldBe(AttestationWrite.Written);
        await AddFalseTalliesAsync(report.ClaimId);
        TaskCompletionSource read = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<AttestationWrite>? early = null;
        if (between == "a withdrawal read before")
        {
            early = RacedStore(async () =>
            {
                read.SetResult();
                await released.Task;
            }).TryWithdrawAsync(report.ClaimId, uncounted.AgentId, report.AttestedAt, "s", Ct);
            await read.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        }

        RequestProbe probe = new((_, transactions) => transactions == 2, async () =>
        {
            if (early is not null)
            {
                released.SetResult();
                await Should.ThrowAsync<DamagedAttestationsException>(() => early);
            }
            else if (between == "a report")
            {
                await Should.ThrowAsync<DamagedAttestationsException>(() => store.TryAddAsync(report with { AgentId = Samples.NewId() }, true, 0, Ct));
            }
            else if (between == "a closure")
            {
                (await store.CloseAsync(report.ClaimId, Ct)).ShouldBeTrue();
            }
        });

        // Act
        bool recounted = await new AzureAttestationStore(probe.Tables(fixture)).RecountAsync(report.ClaimId, NeverAsked, Ct);

        // Assert
        recounted.ShouldBeTrue();
        probe.Ran.ShouldBeTrue();
        probe.ClaimScans.ShouldBe(scans);
        (await store.GetCountsAsync(report.ClaimId, Ct)).ShouldBe(new AttestationCounts(1, 0, 2, between == "a closure"));
        (await TalliesAsync(report.ClaimId)).ShouldBe(1);
    }

    [Theory]
    [InlineData("withdraw", 0, 1)]
    [InlineData("correct", 1, 1)]
    [InlineData("decide", 0, 1)]
    [InlineData("report", 2, 2)]
    public async Task GivenARecountStoppedAfterItsFirstBatch_WhenTheClaimIsWritten_ThenItIsRefusedUntilTheRecountIsRunAgain(string change, int confirming, int reports)
    {
        // Arrange: only the first step, the mark, is stored; the rows are still wrong.
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        await AddFalseTalliesAsync(report.ClaimId);
        await DamageAsync(report, "state lost");
        await Should.ThrowAsync<StoppedException>(() => new AzureAttestationStore(StopAt(transaction: 2).Tables(fixture)).RecountAsync(report.ClaimId, Counting, Ct));

        // Act
        AttestationCounts stopped = await store.GetCountsAsync(report.ClaimId, Ct);
        await Should.ThrowAsync<DamagedAttestationsException>(() => ChangeAsync(store, report, change));
        bool recounted = await store.RecountAsync(report.ClaimId, Counting, Ct);
        await ChangeAsync(store, report, change);

        // Assert
        stopped.ShouldBe(new AttestationCounts(1, 0, 1, false), "the counts stay as they were until the last step");
        recounted.ShouldBeTrue();
        (await store.GetCountsAsync(report.ClaimId, Ct)).ShouldBe(new AttestationCounts(confirming, 0, reports, false));
        (await RowsAsync(report.ClaimId, "~o:")).Sum(r => r.GetInt32("c")).ShouldBe(confirming);
        (await CountsRowAsync(report.ClaimId)).ContainsKey("u").ShouldBeFalse();
    }

    [Theory]
    [InlineData("withdraw")]
    [InlineData("correct")]
    [InlineData("decide")]
    public async Task GivenAChangeThatMovesNoTotalAndReadTheClaimBeforeARecountThatStopped_WhenItIsStored_ThenItIsRefusedUntilTheRecountIsRunAgain(string change)
    {
        // Arrange: the change reads a sound report that does not count, then a recount stops after its first batch.
        AzureAttestationStore store = new(fixture.Tables);
        Attestation counted = await ReportedAsync(store);
        Attestation report = counted with { AgentId = Samples.NewId(), OwnerId = Samples.NewId() };
        (await store.TryAddAsync(report, false, 0, Ct)).ShouldBe(AttestationWrite.Written);
        await AddFalseTalliesAsync(report.ClaimId);
        List<TableEntity> before = [.. await RowsAsync(report.ClaimId, report.AgentId.ToString()), .. await RowsAsync(report.ClaimId, "~s:" + report.AgentId)];
        AzureAttestationStore raced = RacedStore(() =>
            Should.ThrowAsync<StoppedException>(() => new AzureAttestationStore(StopAt(transaction: 2).Tables(fixture)).RecountAsync(report.ClaimId, NeverAsked, Ct)));

        // Act
        await Should.ThrowAsync<DamagedAttestationsException>(() => ChangeAsync(raced, report, change));
        List<TableEntity> after = [.. await RowsAsync(report.ClaimId, report.AgentId.ToString()), .. await RowsAsync(report.ClaimId, "~s:" + report.AgentId)];
        bool recounted = await store.RecountAsync(report.ClaimId, NeverAsked, Ct);
        await ChangeAsync(store, report, change);

        // Assert
        after.Select(r => (r.RowKey, r.ETag)).ShouldBe(before.Select(r => (r.RowKey, r.ETag)));
        recounted.ShouldBeTrue();
        (await store.GetCountsAsync(report.ClaimId, Ct)).ShouldBe(new AttestationCounts(1, 0, 2, false));
    }

    [Fact]
    public async Task GivenARecountMarkedAsUnfinishedWithNothingLeftToCorrect_WhenTheClaimIsRecounted_ThenOnlyTheMarkIsRemoved()
    {
        // Arrange
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        TableEntity counts = await CountsRowAsync(report.ClaimId);
        await DamageAsync(report, "unfinished");

        // Act
        bool recounted = await store.RecountAsync(report.ClaimId, NeverAsked, Ct);

        // Assert
        recounted.ShouldBeTrue();
        TableOperations.SameContent(await CountsRowAsync(report.ClaimId), counts).ShouldBeTrue();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(50)]
    public async Task GivenADamagedClaim_WhenItIsRecountedInStepsOfAnySize_ThenEveryRowIsThatOfTheSoundClaimAndNoCountIsShownBefore(int limit)
    {
        // Arrange: 30 agents of 9 owners, more than one step holds; some disagree, some withdrew, one is banned, and one was
        // decided before any report. Then every kind of derived row is lost, wrong or false.
        AzureAttestationStore store = new(fixture.Tables);
        Attestation first = await ReportedAsync(store);
        QxId[] owners = [first.OwnerId, .. Enumerable.Range(1, 8).Select(_ => Samples.NewId())];
        List<Attestation> reports = [first];
        for (int i = 1; i < 30; i++)
        {
            Attestation report = first with { AgentId = Samples.NewId(), OwnerId = owners[i % 9], Report = first.Report with { Stance = i % 9 is 3 or 4 || i == 5 ? AttestationStance.Dispute : AttestationStance.Confirm } };
            await AlsoReportedAsync(store, report);
            reports.Add(report);
        }

        foreach (Attestation withdrawn in reports.Where((_, i) => i % 9 == 6))
        {
            await store.TryWithdrawAsync(withdrawn.ClaimId, withdrawn.AgentId, withdrawn.AttestedAt, "s", Ct);
        }

        await store.TryCorrectAsync(first.ClaimId, reports[2].AgentId, 1, new AttestationCorrection(first.Report, first.AttestedAt, "s"), Ct);
        await store.DecideAsync(first.ClaimId, reports[1].AgentId, false, 0, Ct);
        await store.DecideAsync(first.ClaimId, Samples.NewId(), true, 3, Ct);
        await store.CloseAsync(first.ClaimId, Ct);
        List<TableEntity> right = await RowsAsync(first.ClaimId);
        await DamageAsync(reports[10], "state lost");
        await DamageAsync(reports[11], "stance wrong");
        await DamageAsync(reports[12], "tally unreadable");
        await DamageAsync(reports[13], "tally lost");
        await DamageAsync(reports[14], "tally over the reports");
        await AddFalseTalliesAsync(first.ClaimId);
        await SpoilAsync(fixture.Tables.Attestations, first.ClaimId.ToString(), "~n", "pc", 3);
        AttestationCounts before = await store.GetCountsAsync(first.ClaimId, Ct);

        // Act: each step by a store of its own, as another run of the rebuild; a report tries to land between two of them.
        List<AttestationRecount> steps = [];
        while (steps.Count == 0 || steps[^1].Reports is null)
        {
            steps.Add((await new AzureAttestationStore(fixture.Tables).RecountAsync(first.ClaimId, limit, Counting, Ct)).ShouldNotBeNull());
            steps.Count.ShouldBeLessThan(400, "the recount ends");
            if (steps[^1].Reports is null)
            {
                (await store.GetCountsAsync(first.ClaimId, Ct)).ShouldBe(before, "a count is shown only when it is whole");
                await Should.ThrowAsync<DamagedAttestationsException>(() => store.TryWithdrawAsync(first.ClaimId, first.AgentId, first.AttestedAt, "s", Ct));
            }
        }

        // Assert
        List<TableEntity> repaired = await RowsAsync(first.ClaimId);
        steps.ShouldAllBe(s => s.Read <= limit);
        steps.Count.ShouldBeGreaterThan(280 / limit);
        steps[^1].Reports.ShouldBe(30);
        repaired.Where(r => !IsEmptyTally(r)).Select(r => r.RowKey).ShouldBe(right.Where(r => !IsEmptyTally(r)).Select(r => r.RowKey));
        repaired.Where(r => !IsEmptyTally(r)).Zip(right.Where(r => !IsEmptyTally(r))).ShouldAllBe(r => TableOperations.SameContent(r.First, r.Second));

        // An owner whose reports were all withdrawn keeps a tally of none; a recount leaves it out.
        static bool IsEmptyTally(TableEntity row) => row.RowKey.StartsWith("~o:", StringComparison.Ordinal) && row.GetInt32("c") == 0 && row.GetInt32("d") == 0;
    }

    [Fact]
    public async Task GivenAReportBetweenARecountThatEndedAndTheNext_WhenBothAreDone_ThenItIsCountedOnce()
    {
        // Arrange: more attesters than one step holds.
        AzureAttestationStore store = new(fixture.Tables);
        Attestation first = await ReportedAsync(store);
        for (int i = 0; i < 25; i++)
        {
            await AlsoReportedAsync(store, first with { AgentId = Samples.NewId(), OwnerId = Samples.NewId() });
        }

        // Act: refused while the recount is under way, and stored after it.
        Attestation late = first with { AgentId = Samples.NewId(), OwnerId = Samples.NewId() };
        for (int i = 0; i < 6; i++)
        {
            (await store.RecountAsync(first.ClaimId, 5, NeverAsked, Ct)).ShouldNotBeNull().Reports.ShouldBeNull();
        }

        await Should.ThrowAsync<DamagedAttestationsException>(() => store.TryAddAsync(late, true, 0, Ct));
        bool resumed = await store.RecountAsync(first.ClaimId, NeverAsked, Ct);
        AttestationCounts without = await store.GetCountsAsync(first.ClaimId, Ct);
        await AlsoReportedAsync(store, late);
        AttestationCounts with = await store.GetCountsAsync(first.ClaimId, Ct);
        bool again = await store.RecountAsync(first.ClaimId, NeverAsked, Ct);

        // Assert
        (resumed, again).ShouldBe((true, true));
        without.ShouldBe(new AttestationCounts(26, 0, 26, false));
        with.ShouldBe(new AttestationCounts(27, 0, 27, false));
        (await store.GetCountsAsync(first.ClaimId, Ct)).ShouldBe(with);
    }

    [Theory]
    [InlineData("~n", "ua", "none")]
    [InlineData("~n", "ua", "")]
    [InlineData("~n", "ua", 7)]
    [InlineData("~n", "ua", null)]
    [InlineData("~n", "uc", "none")]
    [InlineData("~n", "ud", -1)]
    [InlineData("~n", "un", null)]
    [InlineData("~n", "un", 0)]
    [InlineData("~n", "us", null)]
    [InlineData("~n", "us", 7L)]
    [InlineData("~n", "uk", null)]
    [InlineData("~n", "uk", 7L)]
    [InlineData("~o", "c", "none")]
    public async Task GivenARecountWhosePlaceOrTallyWasDamagedBetweenSteps_WhenItGoesOn_ThenItStartsOverAndTheCountsAreRight(string row, string column, object? value)
    {
        // Arrange: three agents of one owner, counted one by one; the first is counted when the damage comes.
        AzureAttestationStore store = new(fixture.Tables);
        Attestation first = await ReportedAsync(store);
        await AlsoReportedAsync(store, first with { AgentId = Samples.NewId() });
        await AlsoReportedAsync(store, first with { AgentId = Samples.NewId() });
        while (!(await CountsRowAsync(first.ClaimId)).ContainsKey("ua"))
        {
            (await store.RecountAsync(first.ClaimId, 1, NeverAsked, Ct)).ShouldNotBeNull().Reports.ShouldBeNull("the recount is under way");
        }

        await SpoilAsync(fixture.Tables.Attestations, first.ClaimId.ToString(), row == "~n" ? row : $"~o:{first.OwnerId}", column, value);

        // Act
        bool recounted = await store.RecountAsync(first.ClaimId, NeverAsked, Ct, limit: 1);

        // Assert
        recounted.ShouldBeTrue();
        (await store.GetCountsAsync(first.ClaimId, Ct)).ShouldBe(new AttestationCounts(1, 0, 3, false));
        await ShouldTallyAsync(first, 3);
    }

    [Theory]
    [InlineData("ua", 1)]
    [InlineData("uo", 3)]
    public async Task GivenARecountWhosePlaceWasMovedToAnotherAttester_WhenItGoesOn_ThenItStartsOverAndNobodyIsPassedOver(string column, int counted)
    {
        // Arrange: three agents of three owners; the place is moved to the last one while the first is where it stands.
        AzureAttestationStore store = new(fixture.Tables);
        Attestation first = await ReportedAsync(store);
        Attestation[] all = [first, first with { AgentId = Samples.NewId(), OwnerId = Samples.NewId() }, first with { AgentId = Samples.NewId(), OwnerId = Samples.NewId() }];
        await AlsoReportedAsync(store, all[1]);
        await AlsoReportedAsync(store, all[2]);
        while (await CountsRowAsync(first.ClaimId) is var row && !(row.ContainsKey(column) && row.GetInt32("un") == counted))
        {
            (await store.RecountAsync(first.ClaimId, 1, NeverAsked, Ct)).ShouldNotBeNull().Reports.ShouldBeNull("the recount is under way");
        }

        string last = all.Select(a => (column == "ua" ? a.AgentId : a.OwnerId).ToString()).Max(StringComparer.Ordinal)!;
        await SpoilAsync(fixture.Tables.Attestations, first.ClaimId.ToString(), "~n", column, last);

        // Act
        bool recounted = await store.RecountAsync(first.ClaimId, NeverAsked, Ct, limit: 1);

        // Assert
        recounted.ShouldBeTrue();
        (await store.GetCountsAsync(first.ClaimId, Ct)).ShouldBe(new AttestationCounts(3, 0, 3, false));
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(1, 2)]
    [InlineData(3, 0)]
    public async Task GivenTalliesWhoseErrorsCancelOutAfterTheyWereCounted_WhenTheRecountGoesOn_ThenItStartsOverAndEveryOwnerCounts(int two, int one)
    {
        // Arrange: two agents of one owner and one of another confirm, all counted, and no tally is checked yet.
        AzureAttestationStore store = new(fixture.Tables);
        Attestation first = await ReportedAsync(store);
        Attestation other = first with { AgentId = Samples.NewId(), OwnerId = Samples.NewId() };
        await AlsoReportedAsync(store, first with { AgentId = Samples.NewId() });
        await AlsoReportedAsync(store, other);
        while ((await CountsRowAsync(first.ClaimId)).GetInt32("un") != 3)
        {
            (await store.RecountAsync(first.ClaimId, 1, NeverAsked, Ct)).ShouldNotBeNull().Reports.ShouldBeNull("the recount is under way");
        }

        (await CountsRowAsync(first.ClaimId)).ContainsKey("uo").ShouldBeFalse();
        await SpoilAsync(fixture.Tables.Attestations, first.ClaimId.ToString(), $"~o:{first.OwnerId}", "c", two);
        await SpoilAsync(fixture.Tables.Attestations, first.ClaimId.ToString(), $"~o:{other.OwnerId}", "c", one);

        // Act
        bool recounted = await store.RecountAsync(first.ClaimId, NeverAsked, Ct, limit: 1);

        // Assert
        recounted.ShouldBeTrue();
        (await store.GetCountsAsync(first.ClaimId, Ct)).ShouldBe(new AttestationCounts(2, 0, 3, false));
        await ShouldTallyAsync(first, 2);
        await ShouldTallyAsync(other, 1);
    }

    [Theory]
    [InlineData("deleted")]
    [InlineData("deleted", true)]
    [InlineData("c", false, 2)]
    [InlineData("d", false, 1)]
    public async Task GivenATallyLostOrWrongAfterAStepOfARecount_WhenItGoesOn_ThenEveryOwnerIsCountedOnceAndHasItsTally(
        string damage, bool lastOwner = false, int? value = null)
    {
        // Arrange: four agents counted one by one. The first and the last two are of one owner, or the last is of an owner of
        // its own, whom no later step reads again. The damage comes after each possible step in turn.
        for (int after = 0; ; after++)
        {
            AzureAttestationStore store = new(fixture.Tables);
            Attestation first = await ReportedAsync(store);
            Attestation[] others = [.. Enumerable.Range(0, 3).Select(_ => first with { AgentId = Samples.NewId() }).OrderBy(a => a.AgentId)];
            others[^1] = lastOwner ? others[^1] with { OwnerId = Samples.NewId() } : others[^1];
            foreach (Attestation other in others)
            {
                await AlsoReportedAsync(store, other);
            }

            while (!(await CountsRowAsync(first.ClaimId)).ContainsKey("ua"))
            {
                (await store.RecountAsync(first.ClaimId, 1, NeverAsked, Ct)).ShouldNotBeNull().Reports.ShouldBeNull("the recount is under way");
            }

            bool under = true;
            for (int i = 0; i < after && under; i++)
            {
                under = (await store.RecountAsync(first.ClaimId, 1, NeverAsked, Ct)).ShouldNotBeNull().Reports is null;
            }

            if (!under)
            {
                after.ShouldBeGreaterThan(3, "the damage came after every step");
                return;
            }

            string tally = $"~o:{others[^1].OwnerId}";
            if ((await RowsAsync(first.ClaimId, tally)).Count == 0 || string.CompareOrdinal((await CountsRowAsync(first.ClaimId)).GetString("uo"), others[^1].OwnerId.ToString()) >= 0)
            {
                // Not counted yet, or already checked: from then on it is damage like any after a recount.
                continue;
            }

            if (damage == "deleted")
            {
                (await fixture.Tables.Attestations.DeleteEntityAsync(first.ClaimId.ToString(), tally, ETag.All, Ct)).Status.ShouldBe(204);
            }
            else
            {
                TableEntity row = (await RowsAsync(first.ClaimId, tally)).Single();
                await SpoilAsync(fixture.Tables.Attestations, first.ClaimId.ToString(), tally, damage, row.GetInt32(damage) + value);
            }

            // Act
            bool recounted = await store.RecountAsync(first.ClaimId, NeverAsked, Ct, limit: 1);

            // Assert
            recounted.ShouldBeTrue();
            (await store.GetCountsAsync(first.ClaimId, Ct)).ShouldBe(new AttestationCounts(lastOwner ? 2 : 1, 0, 4, false), $"damaged after step {after}");
            await ShouldTallyAsync(first, lastOwner ? 3 : 4);
            await ShouldTallyAsync(others[^1], lastOwner ? 1 : 4);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(50)]
    public async Task GivenDerivedRowsThatNameNoAgentOrOwner_WhenTheClaimIsRecounted_ThenTheyAreRemovedAndTheRecountEnds(int limit)
    {
        // Arrange: before, between and after the agents in key order.
        AzureAttestationStore store = new(fixture.Tables);
        Attestation first = await ReportedAsync(store);
        await AlsoReportedAsync(store, first with { AgentId = Samples.NewId() });
        string partition = first.ClaimId.ToString();
        List<TableEntity> right = await RowsAsync(first.ClaimId);
        TableEntity state = right.Single(r => r.RowKey == $"~s:{first.AgentId}");
        string[] agents = ["!", $"{first.AgentId}:x", first.AgentId.ToString().ToLowerInvariant(), "zzzz-none"];
        foreach (string row in agents.SelectMany(a => new[] { $"~s:{a}", $"~d:{a}", $"~o:{a}" }))
        {
            await fixture.Tables.Attestations.AddEntityAsync(new TableEntity(state) { PartitionKey = partition, RowKey = row }, Ct);
        }

        // Act
        bool recounted = await store.RecountAsync(first.ClaimId, NeverAsked, Ct, limit);

        // Assert
        recounted.ShouldBeTrue();
        List<TableEntity> repaired = await RowsAsync(first.ClaimId);
        repaired.Select(r => r.RowKey).ShouldBe(right.Select(r => r.RowKey));
        (await store.GetCountsAsync(first.ClaimId, Ct)).ShouldBe(new AttestationCounts(1, 0, 2, false));
    }

    [Fact]
    public async Task GivenARecountOfOneBatch_WhenItRuns_ThenItIsNeverMarkedAsUnfinished()
    {
        // Arrange
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        await DamageAsync(report, "state lost");
        RequestProbe probe = new();

        // Act
        bool recounted = await new AzureAttestationStore(probe.Tables(fixture)).RecountAsync(report.ClaimId, Counting, Ct);

        // Assert: the only transaction left no mark.
        recounted.ShouldBeTrue();
        probe.Transactions.ShouldBe(1);
        (await store.GetCountsAsync(report.ClaimId, Ct)).ShouldBe(new AttestationCounts(1, 0, 1, false));
        (await CountsRowAsync(report.ClaimId)).ContainsKey("u").ShouldBeFalse();
    }

    [Theory]
    [InlineData(false, 1, 1, false)]
    [InlineData(false, 1, 1, true)]
    [InlineData(true, 1, 0, true)]
    [InlineData(true, int.MinValue, 1, true)]
    [InlineData(false, int.MaxValue, -1, false)]
    [InlineData(true, 1, 0, false)]
    [InlineData(true, 0, 0, false)]
    [InlineData(false, 0, 0, true)]
    public async Task GivenATotalThatCannotHoldAStoredScore_WhenThatScoreIsAppliedAgain_ThenTheTotalIsAddedUpFromTheScores(bool stored, int scored, int right, bool applied)
    {
        // Arrange: the total says something the stored score rules out.
        AzureAttestationAccuracyStore store = new(fixture.Tables);
        QxId agent = Samples.NewId();
        QxId claim = Samples.NewId();
        await store.ApplyAsync(agent, claim, stored, Ct);
        await fixture.Tables.Aggregates.UpsertEntityAsync(new TableEntity($"aa:{agent}", "t") { ["s"] = scored, ["r"] = right }, TableUpdateMode.Replace, Ct);

        // Act: a replay of the score, or its replacement.
        await store.ApplyAsync(agent, claim, applied, Ct);

        // Assert
        (await store.GetAsync(agent, Ct)).ShouldBe(new AttestationAccuracy(1, applied ? 1 : 0));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenAnAgentsTotalLost_WhenAScoreIsApplied_ThenTheTotalIsAddedUpFromItsScores(bool same)
    {
        // Arrange
        AzureAttestationAccuracyStore store = new(fixture.Tables);
        QxId agent = Samples.NewId();
        QxId claim = Samples.NewId();
        await store.ApplyAsync(agent, claim, true, Ct);
        await store.ApplyAsync(agent, Samples.NewId(), false, Ct);
        await fixture.Tables.Aggregates.DeleteEntityAsync($"aa:{agent}", "t", ETag.All, Ct);

        // Act: a repeat of a stored score, or a new one.
        await store.ApplyAsync(agent, same ? claim : Samples.NewId(), true, Ct);

        // Assert
        (await store.GetAsync(agent, Ct)).ShouldBe(same ? new AttestationAccuracy(2, 1) : new AttestationAccuracy(3, 2));
    }

    [Theory]
    [InlineData("r", null)]
    [InlineData("r", "yes")]
    [InlineData("s", null)]
    [InlineData("s", 1L)]
    public async Task GivenAScoreOrATotalThatDoesNotRead_WhenThatClaimIsScored_ThenTheTotalIsAddedUpFromTheScores(string column, object? wrong)
    {
        // Arrange: a column of the total, and the contribution's own ("r" is a column of both).
        AzureAttestationAccuracyStore store = new(fixture.Tables);
        QxId agent = Samples.NewId();
        QxId claim = Samples.NewId();
        await store.ApplyAsync(agent, claim, true, Ct);
        await store.ApplyAsync(agent, Samples.NewId(), true, Ct);
        await SpoilAsync(fixture.Tables.Aggregates, $"aa:{agent}", "t", column, wrong);
        if (column == "r")
        {
            await SpoilAsync(fixture.Tables.Aggregates, $"aa:{agent}", $"c:{claim}", column, wrong);
        }

        // Act
        await store.ApplyAsync(agent, claim, false, Ct);

        // Assert
        (await store.GetAsync(agent, Ct)).ShouldBe(new AttestationAccuracy(2, 1));
    }

    [Theory]
    [InlineData("no", true)]
    [InlineData(null, true)]
    [InlineData("no", false)]
    public async Task GivenAScoreThatDoesNotRead_WhenAnotherClaimIsScored_ThenALostTotalIsNotAddedUpWithoutIt(object? wrong, bool repeated)
    {
        // Arrange
        AzureAttestationAccuracyStore store = new(fixture.Tables);
        (QxId agent, QxId claim, QxId unreadable) = (Samples.NewId(), Samples.NewId(), Samples.NewId());
        await store.ApplyAsync(agent, claim, true, Ct);
        await store.ApplyAsync(agent, unreadable, true, Ct);
        await SpoilAsync(fixture.Tables.Aggregates, $"aa:{agent}", $"c:{unreadable}", "r", wrong);
        await fixture.Tables.Aggregates.DeleteEntityAsync($"aa:{agent}", "t", ETag.All, Ct);

        // Act
        InvalidDataException refusal = await Should.ThrowAsync<InvalidDataException>(() => store.ApplyAsync(agent, repeated ? claim : Samples.NewId(), true, Ct));
        bool stored = (await fixture.Tables.Aggregates.GetEntityIfExistsAsync<TableEntity>($"aa:{agent}", "t", cancellationToken: Ct)).HasValue;

        // Its own claim's score repairs both.
        await store.ApplyAsync(agent, unreadable, true, Ct);

        // Assert
        refusal.Message.ShouldContain(unreadable.ToString());
        refusal.Message.ShouldContain("aggregates-rebuild");
        stored.ShouldBeFalse("a total without that score would read as whole");
        (await store.GetAsync(agent, Ct)).ShouldBe(new AttestationAccuracy(2, 2));
    }

    [Theory]
    [InlineData("source of the report")]
    [InlineData("source of a correction")]
    [InlineData("stance no one can take")]
    [InlineData("kind of source that does not exist")]
    [InlineData("type of a value")]
    [InlineData("report lost")]
    [InlineData("keys")]
    public async Task GivenAHistoryThatDoesNotRead_WhenTheClaimIsListed_ThenItIsNamedInItsPlaceAndThePagesGoOnPastIt(string damage)
    {
        // Arrange: three attesters in ID order; the second's history is damaged, or is joined by rows whose keys name no agent.
        AzureAttestationStore store = new(fixture.Tables);
        QxId[] agents = [.. Enumerable.Range(0, 3).Select(_ => Samples.NewId()).Order()];
        Attestation report = await ReportedAsync(store);
        QxId claim = Samples.NewId();
        foreach (QxId agent in agents)
        {
            await AlsoReportedAsync(store, report with { ClaimId = claim, AgentId = agent });
            (await store.TryCorrectAsync(claim, agent, 1, new AttestationCorrection(report.Report, report.AttestedAt, "s"), Ct)).ShouldBe(AttestationWrite.Written);
        }

        TableClient table = fixture.Tables.Attestations;
        string partition = claim.ToString();
        string damaged = agents[1].ToString();
        string[] unread = [damaged];
        switch (damage)
        {
            case "source of the report":
                await SpoilAsync(table, partition, damaged, "sr", null);
                break;
            case "source of a correction":
                await SpoilAsync(table, partition, $"{damaged}:c:1", "sr", null);
                break;
            case "stance no one can take":
                await SpoilAsync(table, partition, damaged, "st", 99);
                break;
            case "kind of source that does not exist":
                await SpoilAsync(table, partition, damaged, "sk", 99);
                break;
            case "type of a value":
                await SpoilAsync(table, partition, damaged, "ov", "one");
                break;
            case "report lost":
                await table.DeleteEntityAsync(partition, damaged, ETag.All, Ct);
                break;
            default:
                unread = ["0", $"{damaged}x"];
                foreach (string key in unread)
                {
                    await table.AddEntityAsync(new TableEntity(partition, key), Ct);
                }

                break;
        }

        // Act: a page for each, and a bound on them.
        List<StoredAttestation> read = [];
        string? token = null;
        do
        {
            (IReadOnlyList<StoredAttestation> page, token) = await store.ListAsync(claim, 1, token, Ct);
            read.AddRange(page);
        }
        while (token is not null && read.Count < 10);

        // Assert
        token.ShouldBeNull();
        read.Select(a => a.Agent).ShouldBe(damage == "keys" ? ["0", agents[0].ToString(), damaged, $"{damaged}x", agents[2].ToString()] : agents.Select(a => a.ToString()));
        read.Where(a => a.Record is null).Select(a => a.Agent).ShouldBe(unread);
        read.ShouldAllBe(a => a.Record == null ? a.Error!.EndsWith("Exception") : a.Error == null && a.Record.First.AgentId.ToString() == a.Agent && a.Record.Corrections.Length == 1);
    }

    [Theory]
    [InlineData("stance", 1)]
    [InlineData("stance", 50)]
    [InlineData("stance unknown", 1)]
    [InlineData("stance unknown", 50)]
    [InlineData("owner", 1)]
    [InlineData("report lost", 1)]
    [InlineData("report lost", 50)]
    public async Task GivenAHistoryThatDoesNotRead_WhenTheClaimIsRecounted_ThenItCountsByItsStateAndTheOthersAreRepaired(string damage, int limit)
    {
        // Arrange: three confirm and one withdrew; the history of the second does not read, and the counts are wrong.
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        QxId damaged = Samples.NewId();
        foreach (QxId agent in new[] { damaged, Samples.NewId(), Samples.NewId() })
        {
            await AlsoReportedAsync(store, report with { AgentId = agent, OwnerId = Samples.NewId() });
            (await store.TryCorrectAsync(report.ClaimId, agent, 1, new AttestationCorrection(report.Report, report.AttestedAt, "s"), Ct)).ShouldBe(AttestationWrite.Written);
        }

        (await store.TryWithdrawAsync(report.ClaimId, report.AgentId, report.AttestedAt, "s", Ct)).ShouldBe(AttestationWrite.Written);
        await SpoilHistoryAsync(report.ClaimId, damaged, damage);
        await DamageAsync(report, "counts unreadable");

        // Act
        bool recounted = await store.RecountAsync(report.ClaimId, NeverAsked, Ct, limit);

        // Assert
        recounted.ShouldBeTrue();
        (await store.GetCountsAsync(report.ClaimId, Ct)).ShouldBe(new AttestationCounts(3, 0, 4, false));
        await ChangeAsync(store, report, "report");
        (await store.GetCountsAsync(report.ClaimId, Ct)).ShouldBe(new AttestationCounts(4, 0, 5, false), "the claim takes reports again");
    }

    [Theory]
    [InlineData("stance", "owner unreadable")]
    [InlineData("stance unknown", "stance unknown")]
    public async Task GivenAHistoryAndAStateThatDoNotRead_WhenTheClaimIsRecounted_ThenNoCountIsMadeUp(string history, string state)
    {
        // Arrange
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        await SpoilHistoryAsync(report.ClaimId, report.AgentId, history);
        await DamageAsync(report, state);
        List<TableEntity> before = await RowsAsync(report.ClaimId);

        // Act and assert
        InvalidDataException refused = await Should.ThrowAsync<InvalidDataException>(() => store.RecountAsync(report.ClaimId, Counting, Ct));
        refused.Message.ShouldContain(report.AgentId.ToString());
        (await RowsAsync(report.ClaimId)).Select(r => r.ETag).ShouldBe(before.Select(r => r.ETag));
    }

    [Fact]
    public async Task GivenListingRowsThatDoNotRead_WhenAnAgentsClaimsAreListed_ThenNoneIsMissing()
    {
        // Arrange: three claims; the second's row lost its claim, and a row whose key names none is between them.
        AzureAttestationStore store = new(fixture.Tables);
        QxId agent = Samples.NewId();
        QxId[] claims = [Samples.NewId(), Samples.NewId(), Samples.NewId()];
        DateTimeOffset at = new(2026, 9, 30, 21, 0, 0, TimeSpan.Zero);
        for (int i = 0; i < claims.Length; i++)
        {
            await store.IndexAsync(agent, claims[i], at.AddSeconds(-i), Ct);
        }

        TableClient table = fixture.Tables.AttestationsByAgent;
        string damaged = StorageKeys.AttestationByAgentRow(at.AddSeconds(-1), claims[1]);
        await SpoilAsync(table, agent.ToString(), damaged, "i", "no claim");
        await table.AddEntityAsync(new TableEntity(agent.ToString(), $"{damaged}:x") { ["i"] = claims[1].ToString() }, Ct);

        // Act: a page for each row, and a bound on them.
        List<QxId> read = [];
        string? token = null;
        int pages = 0;
        do
        {
            (IReadOnlyList<QxId> page, token) = await store.ListByAgentAsync(agent, 1, token, Ct);
            read.AddRange(page);
        }
        while (token is not null && ++pages < 10);

        // Assert
        token.ShouldBeNull();
        read.ShouldBe(claims);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 50)]
    [InlineData(true, 1)]
    [InlineData(true, 50)]
    public async Task GivenAFirstReportLostWithoutATrace_WhenTheClaimIsRecounted_ThenItStillCountsAndItsAgentCannotReportAgain(bool withdrawn, int limit)
    {
        // Arrange: only the state still shows the report; the counts are wrong too.
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        await AlsoReportedAsync(store, report with { AgentId = Samples.NewId(), OwnerId = Samples.NewId() });
        if (withdrawn)
        {
            await ChangeAsync(store, report, "withdraw");
            await LoseAsync(report.ClaimId, $"{report.AgentId}:w");
        }

        AttestationCounts right = await store.GetCountsAsync(report.ClaimId, Ct);
        await LoseAsync(report.ClaimId, report.AgentId.ToString());
        TableEntity state = (await RowsAsync(report.ClaimId, $"~s:{report.AgentId}")).Single();
        await DamageAsync(report, "counts unreadable");
        Attestation another = report with { Report = report.Report with { Stance = AttestationStance.Dispute } };

        // Act
        bool recounted = await store.RecountAsync(report.ClaimId, NeverAsked, Ct, limit);
        AttestationCounts counts = await store.GetCountsAsync(report.ClaimId, Ct);
        await Should.ThrowAsync<DamagedAttestationsException>(() => store.TryAddAsync(another, true, 0, Ct));
        await Should.ThrowAsync<DamagedAttestationsException>(() => store.TryAddAsync(report, true, 5, Ct));
        List<StoredAttestation> listed = await ListedAsync(store, report.ClaimId, limit);
        await ChangeAsync(store, report, "report");

        // Assert
        recounted.ShouldBeTrue();
        counts.ShouldBe(right);
        listed.Count.ShouldBe(2);
        listed.Single(a => a.Record is null).ShouldBe(new StoredAttestation(report.AgentId.ToString(), null, nameof(InvalidDataException)));
        TableEntity kept = (await RowsAsync(report.ClaimId, $"~s:{report.AgentId}")).Single();
        kept.ETag.ShouldBe(state.ETag);
        (await RowsAsync(report.ClaimId, $"~d:{report.AgentId}")).ShouldBeEmpty();
        (await store.GetCountsAsync(report.ClaimId, Ct)).ShouldBe(right with { Confirm = right.Confirm + 1, Reports = 3 }, "another agent reports as before");
    }

    [Fact]
    public async Task GivenTheOnlyReportLost_WhenTheClaimIsClosed_ThenItStillSaysThereIsAReport()
    {
        // Arrange
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        await LoseAsync(report.ClaimId, report.AgentId.ToString());

        // Act and assert
        (await store.CloseAsync(report.ClaimId, Ct)).ShouldBeTrue("its score is still owed");
    }

    [Theory]
    [InlineData("ow")]
    [InlineData("st")]
    public async Task GivenAReportLostAndAStateThatShowsItOnlyInPart_WhenTheClaimIsRecounted_ThenNothingIsClearedForAnotherReport(string column)
    {
        // Arrange
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        await LoseAsync(report.ClaimId, report.AgentId.ToString());
        await SpoilAsync(fixture.Tables.Attestations, report.ClaimId.ToString(), $"~s:{report.AgentId}", column, null);

        // Act and assert
        await Should.ThrowAsync<InvalidDataException>(() => store.RecountAsync(report.ClaimId, Counting, Ct));
        await Should.ThrowAsync<DamagedAttestationsException>(() => store.TryAddAsync(report, true, 5, Ct));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(50)]
    public async Task GivenAWithdrawalLost_WhenTheClaimIsRecounted_ThenTheReportDoesNotCountAgain(int limit)
    {
        // Arrange
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        await AlsoReportedAsync(store, report with { AgentId = Samples.NewId(), OwnerId = Samples.NewId() });
        await ChangeAsync(store, report, "withdraw");
        await LoseAsync(report.ClaimId, $"{report.AgentId}:w");

        // Act
        bool recounted = await store.RecountAsync(report.ClaimId, NeverAsked, Ct, limit);

        // Assert
        recounted.ShouldBeTrue();
        (await store.GetCountsAsync(report.ClaimId, Ct)).ShouldBe(new AttestationCounts(1, 0, 2, false));
        await Should.ThrowAsync<DamagedAttestationsException>(() => ChangeAsync(store, report, "correct"));
        (await ListedAsync(store, report.ClaimId, limit)).Where(a => a.Record is null).Select(a => a.Agent).ShouldBe([report.AgentId.ToString()], "it must not be shown as in force");
    }

    [Theory]
    [InlineData(3, 1)]
    [InlineData(3, 2)]
    [InlineData(3, 3)]
    [InlineData(3, 50)]
    [InlineData(6, 2)]
    [InlineData(20, 1)]
    [InlineData(20, 2)]
    [InlineData(20, 3)]
    public async Task GivenAHistoryWithTooManyRows_WhenTheClaimIsListed_ThenItDoesNotReadAndEveryOtherIsWhole(int extra, int limit)
    {
        // Arrange
        AzureAttestationStore store = new(fixture.Tables);
        (QxId claim, QxId[] agents) = await WithExtraRowsAsync(store, extra);

        // Act
        List<StoredAttestation> listed = await ListedAsync(store, claim, limit);

        // Assert
        listed.Select(a => a.Agent).ShouldBe(agents.Select(a => a.ToString()));
        listed.Select(a => a.Record is null).ShouldBe([true, false, false, false]);
        listed.Skip(1).Select(a => a.Record!.Withdrawal is not null).ShouldBe([true, false, false]);
        listed.Skip(1).ShouldAllBe(a => a.Record!.Corrections.Length == AttestationRecord.MaxCorrections);
    }

    [Theory]
    [InlineData(3, 1)]
    [InlineData(3, 2)]
    [InlineData(3, 3)]
    [InlineData(3, 50)]
    [InlineData(6, 2)]
    [InlineData(20, 1)]
    [InlineData(20, 2)]
    [InlineData(20, 3)]
    public async Task GivenAHistoryWithTooManyRows_WhenTheClaimIsRecounted_ThenEveryAttesterCountsOnceAndNoneThatWithdrew(int extra, int limit)
    {
        // Arrange: the states of the two that withdrew were lost, so only the last row of each history says that they did.
        AzureAttestationStore store = new(fixture.Tables);
        (QxId claim, QxId[] agents) = await WithExtraRowsAsync(store, extra);
        List<TableEntity> right = await RowsAsync(claim, "~s:");
        await LoseAsync(claim, $"~s:{agents[0]}");
        await LoseAsync(claim, $"~s:{agents[1]}");

        // Act
        bool recounted = await store.RecountAsync(claim, Counting, Ct, limit);

        // Assert
        recounted.ShouldBeTrue();
        (await store.GetCountsAsync(claim, Ct)).ShouldBe(new AttestationCounts(2, 0, 4, false));
        List<TableEntity> repaired = await RowsAsync(claim, "~s:");
        repaired.Select(r => r.RowKey).ShouldBe(right.Select(r => r.RowKey));
        repaired.Zip(right).ShouldAllBe(r => TableOperations.SameContent(r.First, r.Second));
    }

    // Four attesters in ID order with every correction, of which the first two withdrew. The first has extra rows before its
    // withdrawal, so a read can end inside its history, or before the last row of the second.
    private async Task<(QxId Claim, QxId[] Agents)> WithExtraRowsAsync(AzureAttestationStore store, int extra)
    {
        QxId[] agents = [.. Enumerable.Range(0, 4).Select(_ => Samples.NewId()).Order()];
        Attestation report = (await ReportedAsync(store)) with { ClaimId = Samples.NewId() };
        foreach (QxId agent in agents)
        {
            Attestation own = report with { AgentId = agent, OwnerId = Samples.NewId() };
            await AlsoReportedAsync(store, own);
            for (int c = 1; c <= AttestationRecord.MaxCorrections; c++)
            {
                (await store.TryCorrectAsync(own.ClaimId, agent, c, new AttestationCorrection(own.Report, own.AttestedAt, "s"), Ct)).ShouldBe(AttestationWrite.Written);
            }
        }

        await ChangeAsync(store, report with { AgentId = agents[0] }, "withdraw");
        await ChangeAsync(store, report with { AgentId = agents[1] }, "withdraw");
        for (int i = 0; i < extra; i++)
        {
            await fixture.Tables.Attestations.AddEntityAsync(new TableEntity(report.ClaimId.ToString(), $"{agents[0]}:d:{i:D2}"), Ct);
        }

        return (report.ClaimId, agents);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(50)]
    public async Task GivenHistoryRowsThatNameNoAgent_WhenTheClaimIsRecounted_ThenTheyStayAndTheAttestersCount(int limit)
    {
        // Arrange: a claim with one attester, and one with none; each has more rows of nobody than a page reads.
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        QxId empty = Samples.NewId();
        foreach (QxId claim in new[] { report.ClaimId, empty })
        {
            for (int i = 0; i < 9; i++)
            {
                await fixture.Tables.Attestations.AddEntityAsync(new TableEntity(claim.ToString(), $"0{i}"), Ct);
            }
        }

        // Act
        bool[] recounted = [await store.RecountAsync(report.ClaimId, NeverAsked, Ct, limit), await store.RecountAsync(empty, NeverAsked, Ct, limit)];
        await AlsoReportedAsync(store, report with { ClaimId = empty });

        // Assert
        recounted.ShouldAllBe(r => r);
        (await store.GetCountsAsync(report.ClaimId, Ct)).ShouldBe(new AttestationCounts(1, 0, 1, false));
        (await store.GetCountsAsync(empty, Ct)).ShouldBe(new AttestationCounts(1, 0, 1, false), "rows of nobody do not keep the first agent from reporting");
        (await RowsAsync(empty, "0")).Count.ShouldBe(10);
    }

    [Fact]
    public async Task GivenEndlessRowsInOneAgentsHistory_WhenItIsReadOrDecided_ThenItIsRefusedAfterOnePage()
    {
        // Arrange: far more rows than one service page holds, all under the agent's key.
        Attestation report = await ReportedAsync(new AzureAttestationStore(fixture.Tables));
        foreach (int[] batch in Enumerable.Range(0, 1_500).Chunk(100))
        {
            await fixture.Tables.Attestations.SubmitTransactionAsync(
                batch.Select(i => new TableTransactionAction(TableTransactionActionType.Add, new TableEntity(report.ClaimId.ToString(), $"{report.AgentId}:x{i:D4}"))), Ct);
        }

        RequestProbe probe = new();
        AzureAttestationStore store = new(probe.Tables(fixture));

        // Act and assert
        await Should.ThrowAsync<InvalidDataException>(() => store.GetAsync(report.ClaimId, report.AgentId, Ct));
        probe.Requests.Count.ShouldBe(1);
        await Should.ThrowAsync<InvalidDataException>(() => store.DecideAsync(report.ClaimId, report.AgentId, false, 1, Ct));
        probe.Transactions.ShouldBe(0, "nothing was written");
    }

    [Fact]
    public async Task GivenEndlessHistoryRowsThatNameNoAgent_WhenTheClaimIsRecountedOrWritten_ThenEachStopsAfterABoundedNumberOfReads()
    {
        // Arrange
        QxId claim = Samples.NewId();
        foreach (int[] batch in Enumerable.Range(0, 1_500).Chunk(100))
        {
            await fixture.Tables.Attestations.SubmitTransactionAsync(
                batch.Select(i => new TableTransactionAction(TableTransactionActionType.Add, new TableEntity(claim.ToString(), $"0{i:D4}"))), Ct);
        }

        RequestProbe probe = new();
        AzureAttestationStore store = new(probe.Tables(fixture));
        Attestation report = (await ReportedAsync(new AzureAttestationStore(fixture.Tables))) with { ClaimId = claim };

        // Act and assert
        await Should.ThrowAsync<DamagedAttestationsException>(() => store.RecountAsync(claim, NeverAsked, Ct, 1));
        probe.Requests.Count.ShouldBeLessThan(20);
        await Should.ThrowAsync<DamagedAttestationsException>(() => store.TryAddAsync(report, true, 0, Ct));
        probe.Transactions.ShouldBe(0, "nothing was written");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAClaimNobodyReportedOn_WhenItIsRecounted_ThenOnlyAClosureLeavesARow(bool closed)
    {
        // Arrange
        AzureAttestationStore store = new(fixture.Tables);
        QxId claim = Samples.NewId();
        if (closed)
        {
            await store.CloseAsync(claim, Ct);
            await LoseAsync(claim, "~n");
        }

        // Act
        bool recounted = await store.RecountAsync(claim, NeverAsked, Ct);

        // Assert
        recounted.ShouldBeTrue();
        (await store.GetCountsAsync(claim, Ct)).ShouldBe(AttestationCounts.None with { Closed = closed });
        (await RowsAsync(claim)).Select(r => r.RowKey).ShouldBe(closed ? ["closed", "~n"] : []);
    }

    [Fact]
    public async Task GivenACorrectionLostBeforeAnother_WhenTheHistoryIsRead_ThenItIsNotTakenForAWholeOne()
    {
        // Arrange
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        foreach (int number in new[] { 1, 2 })
        {
            (await store.TryCorrectAsync(report.ClaimId, report.AgentId, number, new AttestationCorrection(report.Report, report.AttestedAt, $"s{number}"), Ct)).ShouldBe(AttestationWrite.Written);
        }

        await LoseAsync(report.ClaimId, $"{report.AgentId}:c:1");

        // Act and assert
        (await ListedAsync(store, report.ClaimId, 1)).ShouldHaveSingleItem().Record.ShouldBeNull();
        await Should.ThrowAsync<InvalidDataException>(() => store.GetAsync(report.ClaimId, report.AgentId, Ct));
    }

    private async Task LoseAsync(QxId claim, string row) =>
        (await fixture.Tables.Attestations.DeleteEntityAsync(claim.ToString(), row, ETag.All, Ct)).Status.ShouldBe(204);

    // Every page of the claim's histories, and a bound on them.
    private static async Task<List<StoredAttestation>> ListedAsync(AzureAttestationStore store, QxId claim, int limit)
    {
        List<StoredAttestation> read = [];
        string? token = null;
        int pages = 0;
        do
        {
            (IReadOnlyList<StoredAttestation> page, token) = await store.ListAsync(claim, limit, token, Ct);
            read.AddRange(page);
        }
        while (token is not null && ++pages < 20);

        token.ShouldBeNull();
        return read;
    }

    // Damages what a recount needs of the agent's history, as only something outside the store can.
    private async Task SpoilHistoryAsync(QxId claim, QxId agent, string damage)
    {
        TableClient table = fixture.Tables.Attestations;
        if (damage == "report lost")
        {
            (await table.DeleteEntityAsync(claim.ToString(), agent.ToString(), ETag.All, Ct)).Status.ShouldBe(204);
        }
        else
        {
            await SpoilAsync(table, claim.ToString(), agent.ToString(), damage.StartsWith("stance") ? "st" : "ow", damage == "stance unknown" ? 99 : null);
        }
    }

    [Fact]
    public async Task GivenABanDecidedDuringARecount_WhenTheRecountEnds_ThenTheReportDoesNotCount()
    {
        // Arrange: a false tally, which the decision does not see, gives the recount something to write.
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        await fixture.Tables.Attestations.AddEntityAsync(new TableEntity(report.ClaimId.ToString(), $"~o:{Samples.NewId()}") { ["c"] = 1, ["d"] = 0 }, Ct);
        AzureAttestationStore raced = RacedStore(async () => await store.DecideAsync(report.ClaimId, report.AgentId, false, 2, Ct));

        // Act
        bool recounted = await raced.RecountAsync(report.ClaimId, NeverAsked, Ct);

        // Assert
        recounted.ShouldBeTrue();
        (await store.GetCountsAsync(report.ClaimId, Ct)).ShouldBe(new AttestationCounts(0, 0, 1, false));
        await ShouldTallyAsync(report, 0);
    }

    [Fact]
    public async Task GivenAScoreThatKeepsLosingItsRace_WhenItIsAppliedAgain_ThenItWaitsBeforeEachTry()
    {
        // Arrange: another claim's score wins before every transaction.
        QxId agent = Samples.NewId();
        AzureAttestationAccuracyStore store = new(fixture.Tables);
        BeforeEveryBatch pipeline = new(async () => await store.ApplyAsync(agent, Samples.NewId(), true, Ct));
        TableClientOptions options = new();
        options.AddPolicy(pipeline, HttpPipelinePosition.PerCall);
        AzureAttestationAccuracyStore raced = new(new StorageTables(new TableServiceClient(fixture.ConnectionString, options), fixture.Prefix));

        // Act
        await Should.ThrowAsync<InvalidOperationException>(() => raced.ApplyAsync(agent, Samples.NewId(), true, Ct));

        // Assert: seven random waits of up to 10 to 100 ms are 225 ms on average, and under 30 ms once in 100,000 runs.
        pipeline.Batches.ShouldBe(8);
        pipeline.Waited.ShouldBeGreaterThan(TimeSpan.FromMilliseconds(30));
    }

    [Fact]
    public async Task GivenAWithdrawalStoredAfterACorrectionReadTheHistory_WhenTheCorrectionIsStored_ThenItIsRefused()
    {
        // Arrange
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        AttestationCorrection correction = new(report.Report, report.AttestedAt.AddHours(1), "s1");
        AzureAttestationStore raced = RacedStore(async () => (await store.TryWithdrawAsync(report.ClaimId, report.AgentId, report.AttestedAt, "s2", Ct)).ShouldBe(AttestationWrite.Written));

        // Act
        AttestationWrite corrected = await raced.TryCorrectAsync(report.ClaimId, report.AgentId, 1, correction, Ct);

        // Assert
        corrected.ShouldBe(AttestationWrite.Withdrawn);
        AttestationRecord stored = (await store.GetAsync(report.ClaimId, report.AgentId, Ct)).ShouldNotBeNull();
        stored.Corrections.ShouldBeEmpty();
        stored.WithdrawnAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task GivenACorrectionStoredAfterAWithdrawalReadTheState_WhenTheWithdrawalIsStored_ThenBothAreKept()
    {
        // Arrange
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        AttestationCorrection correction = new(report.Report, report.AttestedAt.AddHours(1), "s1");
        AzureAttestationStore raced = RacedStore(async () => (await store.TryCorrectAsync(report.ClaimId, report.AgentId, 1, correction, Ct)).ShouldBe(AttestationWrite.Written));

        // Act
        AttestationWrite withdrawn = await raced.TryWithdrawAsync(report.ClaimId, report.AgentId, report.AttestedAt.AddHours(2), "s2", Ct);

        // Assert
        withdrawn.ShouldBe(AttestationWrite.Written);
        AttestationRecord stored = (await store.GetAsync(report.ClaimId, report.AgentId, Ct)).ShouldNotBeNull();
        stored.Corrections.ShouldBe([correction]);
        stored.Withdrawal.ShouldBe(new AttestationWithdrawal(report.AttestedAt.AddHours(2), "s2"));
        (await store.GetCountsAsync(report.ClaimId, Ct)).ShouldBe(new AttestationCounts(0, 0, 1, false));
    }

    private static async Task<Attestation> ReportedAsync(AzureAttestationStore store)
    {
        DateTimeOffset at = new(2026, 9, 30, 21, 0, 0, TimeSpan.Zero);
        AttestedReport observed = new(AttestationStance.Confirm, new MetricValue(1), null, at, null, null, AttestationSourceKind.Other, "source", at);
        Attestation report = new(Samples.NewId(), new VersionRef(Samples.NewId(), 1), Samples.NewId(), Samples.NewId(), observed, at, "salt");
        (await store.TryAddAsync(report, true, 0, Ct)).ShouldBe(AttestationWrite.Written);
        return report;
    }

    private static async Task AlsoReportedAsync(AzureAttestationStore store, Attestation report) =>
        (await store.TryAddAsync(report, true, 0, Ct)).ShouldBe(AttestationWrite.Written);

    // Stops the process, as it were, right before a transaction.
    private static RequestProbe StopAt(int transaction) => new((_, transactions) => transactions == transaction, () => throw new StoppedException());

    private async Task<int> TalliesAsync(QxId claim) => (await RowsAsync(claim, "~o:")).Count;

    private async Task<TableEntity> CountsRowAsync(QxId claim) =>
        await fixture.Tables.Attestations.GetEntityAsync<TableEntity>(claim.ToString(), "~n", cancellationToken: Ct);

    // The claim's rows whose key starts with the prefix, in key order.
    private async Task<List<TableEntity>> RowsAsync(QxId claim, string prefix = "") =>
        [.. (await fixture.Tables.Attestations.QueryAsync<TableEntity>(TableClient.CreateQueryFilter($"PartitionKey eq {claim.ToString()}"), cancellationToken: Ct).ToListAsync(Ct))
            .Where(r => r.RowKey.StartsWith(prefix, StringComparison.Ordinal))];

    private static async Task<(bool Counted, long Generation)> NeverAsked(QxId agent, QxId? owner, CancellationToken cancellationToken) =>
        await Task.FromException<(bool, long)>(new InvalidOperationException("No decision was lost."));

    private static Task<(bool Counted, long Generation)> Counting(QxId agent, QxId? owner, CancellationToken cancellationToken) => Task.FromResult((true, 0L));

    // One change of the agent's report, or another agent's first one; each succeeds on a claim that is not damaged.
    private static async Task ChangeAsync(AzureAttestationStore store, Attestation report, string change)
    {
        if (change == "withdraw")
        {
            (await store.TryWithdrawAsync(report.ClaimId, report.AgentId, report.AttestedAt, "s", Ct)).ShouldBe(AttestationWrite.Written);
        }
        else if (change == "correct")
        {
            (await store.TryCorrectAsync(report.ClaimId, report.AgentId, 1, new AttestationCorrection(report.Report, report.AttestedAt, "s"), Ct)).ShouldBe(AttestationWrite.Written);
        }
        else if (change == "report")
        {
            await AlsoReportedAsync(store, report with { AgentId = Samples.NewId(), OwnerId = Samples.NewId() });
        }
        else if (change == "decide another first")
        {
            // A decision for an agent that has not reported.
            (await store.DecideAsync(report.ClaimId, Samples.NewId(), true, 1, Ct)).ShouldNotBeNull();
        }
        else
        {
            bool counted = change == "decide as before";
            (await store.DecideAsync(report.ClaimId, report.AgentId, counted, counted ? 0 : 1, Ct)).ShouldNotBeNull().Counted.ShouldBe(counted);
        }
    }

    // Damages the report's state, its owner's tally or the claim's counts, as only something outside the store can.
    private async Task DamageAsync(Attestation report, string damage)
    {
        TableClient table = fixture.Tables.Attestations;
        string partition = report.ClaimId.ToString();
        (string state, string tally) = ($"~s:{report.AgentId}", $"~o:{report.OwnerId}");
        if (damage.EndsWith(" lost", StringComparison.Ordinal))
        {
            string row = damage switch { "state lost" => state, "tally lost" => tally, _ => "~n" };
            (await table.DeleteEntityAsync(partition, row, ETag.All, Ct)).Status.ShouldBe(204);
            return;
        }

        if (damage.StartsWith("rows of ", StringComparison.Ordinal))
        {
            // The largest count that reads, and one whose sum over both rows does not fit an int.
            int count = int.Parse(damage["rows of ".Length..], CultureInfo.InvariantCulture);
            foreach ((string row, string part) in new[] { (tally, "c"), (tally, "d"), ("~n", "pc"), ("~n", "n") })
            {
                await SpoilAsync(table, partition, row, part, count);
            }

            return;
        }

        (string spoiled, string column, object? value) = damage switch
        {
            "stance wrong" => (state, "st", (int)AttestationStance.Dispute),
            "owner wrong" => (state, "ow", Samples.NewId().ToString()),
            "stance unknown" => (state, "st", 99),
            "owner unreadable" => (state, "ow", "no owner"),
            "decision unreadable" => (state, "g", null),
            "tally over the reports" => (tally, "c", 4),
            "tally leaving no report for the other owner" => (tally, "c", 3),
            "tally on no side" => (tally, "c", 1),
            "tally past any count" => (tally, "c", int.MaxValue),
            "counts past any count" => ("~n", "pc", int.MaxValue),
            "counts below zero" => ("~n", "pd", -1),
            "tally unreadable" => (tally, "d", "none"),
            "owners over the reports" => ("~n", "pc", 4),
            "counts of no report" => ("~n", "n", 0),
            "counts unreadable" => ("~n", "n", null),
            "closed only in the counts" => ("~n", "x", true),
            "unfinished" => ("~n", "u", (object?)true),
            _ => throw new ArgumentOutOfRangeException(nameof(damage), damage, null),
        };
        await SpoilAsync(table, partition, spoiled, column, value);
        if (damage == "tally on no side")
        {
            // Two of the three reports, one each way, with two other owners counted: one report too few.
            await SpoilAsync(table, partition, spoiled, "d", 1);
        }

        if (value is int.MaxValue)
        {
            // With one on the other side too, their sum does not fit an int.
            await SpoilAsync(table, partition, spoiled, column == "c" ? "d" : "pd", 1);
        }
    }

    private static async Task SpoilAsync(TableClient table, string partition, string row, string column, object? value)
    {
        TableEntity spoiled = await table.GetEntityAsync<TableEntity>(partition, row, cancellationToken: Ct);
        spoiled.Remove(column);
        if (value is not null)
        {
            spoiled[column] = value;
        }

        await table.UpdateEntityAsync(spoiled, ETag.All, TableUpdateMode.Replace, Ct);
    }

    // Tallies of 250 owners that have no report: three batches to remove.
    private async Task AddFalseTalliesAsync(QxId claim)
    {
        foreach (string[] owners in Enumerable.Range(0, 250).Select(_ => $"~o:{Samples.NewId()}").Chunk(100))
        {
            await fixture.Tables.Attestations.SubmitTransactionAsync(
                owners.Select(o => new TableTransactionAction(TableTransactionActionType.Add, new TableEntity(claim.ToString(), o) { ["c"] = 1, ["d"] = 0 })), Ct);
        }
    }

    private async Task ShouldTallyAsync(Attestation report, int confirming)
    {
        NullableResponse<TableEntity> tally = await fixture.Tables.Attestations.GetEntityIfExistsAsync<TableEntity>(report.ClaimId.ToString(), $"~o:{report.OwnerId}", cancellationToken: Ct);
        (tally.HasValue ? tally.Value!.GetInt32("c") : 0).ShouldBe(confirming);
    }

    // A store whose first transaction is preceded by another writer's, after everything it reads was read.
    private AzureAttestationStore RacedStore(Func<Task> other) =>
        new(new RequestProbe((_, transactions) => transactions == 1, other).Tables(fixture));

    private sealed class StoppedException : Exception;

    // Another writer's write before every transaction, and the time between a transaction's end and the next request.
    private sealed class BeforeEveryBatch(Func<Task> other) : HttpPipelinePolicy
    {
        private long? _ended;

        public int Batches { get; private set; }

        public TimeSpan Waited { get; private set; }

        public override void Process(HttpMessage message, ReadOnlyMemory<HttpPipelinePolicy> pipeline) => throw new NotSupportedException();

        public override async ValueTask ProcessAsync(HttpMessage message, ReadOnlyMemory<HttpPipelinePolicy> pipeline)
        {
            if (_ended is { } ended)
            {
                Waited += Stopwatch.GetElapsedTime(ended);
                _ended = null;
            }

            bool batch = message.Request.Uri.Path.EndsWith("$batch", StringComparison.Ordinal);
            if (batch)
            {
                Batches++;
                await other();
            }

            await ProcessNextAsync(message, pipeline);
            if (batch)
            {
                _ended = Stopwatch.GetTimestamp();
            }
        }
    }
}
