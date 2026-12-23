// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Diagnostics;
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

/// <summary>The rebuild of attestation counts from the insert-only reports, after derived rows were lost or damaged.</summary>
public sealed class AzureAttestationRepairTests(AzuriteFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenEveryDerivedRowLostOrWrong_WhenEachAttesterIsDecidedAndTheClaimRecounted_ThenTheCountsAreRight()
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
        string partition = claim.ToString();
        TableClient table = fixture.Tables.Attestations;
        List<TableEntity> derived = await table.QueryAsync<TableEntity>(TableClient.CreateQueryFilter($"PartitionKey eq {partition} and RowKey ge {"~"}"), cancellationToken: Ct).ToListAsync(Ct);
        foreach (TableEntity row in derived)
        {
            await table.DeleteEntityAsync(row.PartitionKey, row.RowKey, ETag.All, Ct);
        }

        await table.AddEntityAsync(new TableEntity(partition, $"~o:{Samples.NewId()}") { ["c"] = 4, ["d"] = 0 }, Ct);

        // Act: the decisions bring the tallies back, so those are lost again for the recount to have more than one batch to correct.
        foreach (QxId agent in agents)
        {
            (await store.DecideAsync(claim, agent, true, 1, Ct)).ShouldNotBeNull();
        }

        List<TableEntity> tallies = await table.QueryAsync<TableEntity>(TableClient.CreateQueryFilter($"PartitionKey eq {partition} and RowKey ge {"~o:"} and RowKey lt {"~o;"}"), cancellationToken: Ct).ToListAsync(Ct);
        tallies.Count.ShouldBeGreaterThan(100);
        foreach (TableEntity row in tallies.Where(r => r.GetInt32("c") != 4))
        {
            await table.DeleteEntityAsync(row.PartitionKey, row.RowKey, ETag.All, Ct);
        }

        bool recounted = await store.RecountAsync(claim, Ct);

        // Assert
        recounted.ShouldBeTrue();
        right.ShouldBe(new AttestationCounts(Owners - 2, 1, Owners, false));
        (await store.GetCountsAsync(claim, Ct)).ShouldBe(right);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenAClosedClaimWhoseDerivedRowsWereLost_WhenAnAgentReports_ThenItStaysClosed(bool attested)
    {
        // Arrange
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        QxId claim = attested ? report.ClaimId : Samples.NewId();
        (await store.CloseAsync(claim, Ct)).ShouldBe(attested);
        Attestation late = report with { ClaimId = claim, AgentId = Samples.NewId() };
        await fixture.Tables.Attestations.DeleteEntityAsync(claim.ToString(), "~n", ETag.All, Ct);

        // Act: refused at once, after another write made the counts row again, and after the recount.
        AttestationWrite lost = await store.TryAddAsync(late, true, 0, Ct);
        await store.DecideAsync(claim, report.AgentId, false, 1, Ct);
        AttestationWrite decided = await store.TryAddAsync(late, true, 0, Ct);
        bool recounted = await store.RecountAsync(claim, Ct);
        AttestationWrite repaired = await store.TryAddAsync(late, true, 0, Ct);

        // Assert
        (lost, decided, repaired).ShouldBe((AttestationWrite.Closed, AttestationWrite.Closed, AttestationWrite.Closed));
        recounted.ShouldBeTrue();
        (await store.GetCountsAsync(claim, Ct)).ShouldBe(new AttestationCounts(0, 0, attested ? 1 : 0, true));
    }

    [Fact]
    public async Task GivenAnAttestedClaimWhoseCountsWereLost_WhenItIsClosed_ThenItSaysThereIsAReport()
    {
        // Arrange
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        await fixture.Tables.Attestations.DeleteEntityAsync(report.ClaimId.ToString(), "~n", ETag.All, Ct);

        // Act
        bool any = await store.CloseAsync(report.ClaimId, Ct);

        // Assert
        any.ShouldBeTrue("the caller scores the reports only when there are any");
        (await store.GetCountsAsync(report.ClaimId, Ct)).ShouldBe(new AttestationCounts(1, 0, 1, true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAClosureStoredAfterAReportReadTheClaim_WhenTheReportIsStored_ThenItIsRefused(bool damaged)
    {
        // Arrange: no counts row, so the report's transaction has none to be conditional on; or one whose copy of the
        // closure is wrong, so the closure has nothing to correct in it.
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = (await ReportedAsync(store)) with { ClaimId = Samples.NewId() };
        if (damaged)
        {
            await fixture.Tables.Attestations.AddEntityAsync(new TableEntity(report.ClaimId.ToString(), "~n") { ["pc"] = 0, ["pd"] = 0, ["n"] = 0, ["x"] = true }, Ct);
        }

        AzureAttestationStore raced = RacedStore(async () => await store.CloseAsync(report.ClaimId, Ct));

        // Act
        AttestationWrite written = await raced.TryAddAsync(report, true, 0, Ct);

        // Assert
        written.ShouldBe(AttestationWrite.Closed);
        (await store.GetCountsAsync(report.ClaimId, Ct)).ShouldBe(new AttestationCounts(0, 0, 0, true));
    }

    [Theory]
    [InlineData("withdraw", "~s")]
    [InlineData("withdraw", "~o")]
    [InlineData("withdraw", "~n")]
    [InlineData("correct", "~s")]
    [InlineData("correct", "~n")]
    [InlineData("decide", "~s")]
    [InlineData("decide", "~n")]
    [InlineData("ban", "~s")]
    [InlineData("ban", "~o")]
    [InlineData("ban", "~n")]
    public async Task GivenOnlyOneDerivedRowLost_WhenTheAgentsReportChanges_ThenTheTallyAndTheCountsAreRight(string change, string lost)
    {
        // Arrange: two agents of one owner and one of another confirm; the first agent's rows are the ones lost.
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        await AlsoReportedAsync(store, report with { AgentId = Samples.NewId() });
        await AlsoReportedAsync(store, report with { AgentId = Samples.NewId(), OwnerId = Samples.NewId() });
        TableClient table = fixture.Tables.Attestations;
        string row = lost switch { "~s" => $"~s:{report.AgentId}", "~o" => $"~o:{report.OwnerId}", _ => lost };
        (await table.DeleteEntityAsync(report.ClaimId.ToString(), row, ETag.All, Ct)).Status.ShouldBe(204);

        // Act: a decision of a later generation follows each, as a walk would make it.
        if (change == "withdraw")
        {
            (await store.TryWithdrawAsync(report.ClaimId, report.AgentId, report.AttestedAt, "s", Ct)).ShouldBe(AttestationWrite.Written);
        }
        else if (change == "correct")
        {
            (await store.TryCorrectAsync(report.ClaimId, report.AgentId, 1, new AttestationCorrection(report.Report, report.AttestedAt, "s"), Ct)).ShouldBe(AttestationWrite.Written);
        }

        (await store.DecideAsync(report.ClaimId, report.AgentId, change != "ban", 1, Ct)).ShouldNotBeNull();

        // Assert
        bool counts = change is not ("withdraw" or "ban");
        await ShouldTallyAsync(report, counts ? 2 : 1);
        (await store.GetCountsAsync(report.ClaimId, Ct)).ShouldBe(new AttestationCounts(2, 0, 3, false));
    }

    [Theory]
    [InlineData("withdraw")]
    [InlineData("correct")]
    public async Task GivenAnOnlyAgentsLostState_WhenItsReportChanges_ThenItsOwnerIsNotLeftCounted(string change)
    {
        // Arrange
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        await fixture.Tables.Attestations.DeleteEntityAsync(report.ClaimId.ToString(), $"~s:{report.AgentId}", ETag.All, Ct);

        // Act
        AttestationWrite written = change == "withdraw"
            ? await store.TryWithdrawAsync(report.ClaimId, report.AgentId, report.AttestedAt, "s", Ct)
            : await store.TryCorrectAsync(report.ClaimId, report.AgentId, 1, new AttestationCorrection(report.Report, report.AttestedAt, "s"), Ct);

        // Assert: undecided until its standing is applied again, at any generation from 0.
        written.ShouldBe(AttestationWrite.Written);
        (await store.GetCountsAsync(report.ClaimId, Ct)).ShouldBe(new AttestationCounts(0, 0, 1, false));
        TableEntity state = await fixture.Tables.Attestations.GetEntityAsync<TableEntity>(report.ClaimId.ToString(), $"~s:{report.AgentId}", cancellationToken: Ct);
        (state.GetInt64("g"), state.GetBoolean("w")).ShouldBe((-1L, change == "withdraw"));
    }

    [Fact]
    public async Task GivenTheCountsLost_WhenAnotherAgentReports_ThenEveryReportIsCounted()
    {
        // Arrange
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        await fixture.Tables.Attestations.DeleteEntityAsync(report.ClaimId.ToString(), "~n", ETag.All, Ct);

        // Act
        await AlsoReportedAsync(store, report with { AgentId = Samples.NewId(), OwnerId = Samples.NewId() });

        // Assert
        (await store.GetCountsAsync(report.ClaimId, Ct)).ShouldBe(new AttestationCounts(2, 0, 2, false));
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
    [InlineData("none", 1)]
    [InlineData("uncounted withdrawal read before", 1)]
    [InlineData("uncounted withdrawal", 2)]
    [InlineData("report", 2)]
    public async Task GivenARepairOfSeveralBatches_WhenItRuns_ThenItReadsTheClaimAgainOnlyAfterAWriteThatMovesTheTotals(string between, int scans)
    {
        // Arrange: 250 tallies of owners that have no report take three batches; one report counts and one does not. A
        // withdrawal of the latter moves no total; one that finds the repair unfinished finishes it, so this one starts again.
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        Attestation uncounted = report with { AgentId = Samples.NewId(), OwnerId = Samples.NewId() };
        (await store.TryAddAsync(uncounted, false, 0, Ct)).ShouldBe(AttestationWrite.Written);
        TableClient table = fixture.Tables.Attestations;
        await AddFalseTalliesAsync(report.ClaimId);
        TaskCompletionSource read = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<AttestationWrite>? early = null;
        if (between == "uncounted withdrawal read before")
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
                (await early).ShouldBe(AttestationWrite.Written);
            }
            else if (between == "report")
            {
                await AlsoReportedAsync(store, report with { AgentId = Samples.NewId(), OwnerId = Samples.NewId() });
            }
            else if (between != "none")
            {
                (await store.TryWithdrawAsync(report.ClaimId, uncounted.AgentId, report.AttestedAt, "s", Ct)).ShouldBe(AttestationWrite.Written);
            }
        });

        // Act
        bool recounted = await new AzureAttestationStore(probe.Tables(fixture)).RecountAsync(report.ClaimId, Ct);

        // Assert
        recounted.ShouldBeTrue();
        probe.ClaimScans.ShouldBe(scans);
        int counted = between == "report" ? 2 : 1;
        (await store.GetCountsAsync(report.ClaimId, Ct)).ShouldBe(new AttestationCounts(counted, 0, counted + 1, false));
        (await table.QueryAsync<TableEntity>(TableClient.CreateQueryFilter($"PartitionKey eq {report.ClaimId.ToString()} and RowKey ge {"~o:"} and RowKey lt {"~o;"}"), cancellationToken: Ct).CountAsync(Ct)).ShouldBe(counted);
    }

    [Fact]
    public async Task GivenAWithdrawalWhoseRepairIsOutrunAfterItsFirstBatch_WhenItIsStored_ThenTheOwnerIsNotLeftCounted()
    {
        // Arrange: the first of three batches restores the lost state, so it alone no longer shows that the rest is wrong.
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        await AddFalseTalliesAsync(report.ClaimId);
        await fixture.Tables.Attestations.DeleteEntityAsync(report.ClaimId.ToString(), $"~s:{report.AgentId}", ETag.All, Ct);
        RequestProbe probe = new(
            (_, transactions) => transactions == 2,
            async () => await AlsoReportedAsync(store, report with { AgentId = Samples.NewId(), OwnerId = Samples.NewId() }));

        // Act
        AttestationWrite withdrawn = await new AzureAttestationStore(probe.Tables(fixture)).TryWithdrawAsync(report.ClaimId, report.AgentId, report.AttestedAt, "s", Ct);

        // Assert
        withdrawn.ShouldBe(AttestationWrite.Written);
        await ShouldTallyAsync(report, 0);
        (await store.GetCountsAsync(report.ClaimId, Ct)).ShouldBe(new AttestationCounts(1, 0, 2, false));
    }

    [Theory]
    [InlineData("withdraw", 0, 1)]
    [InlineData("correct", 1, 1)]
    [InlineData("decide", 1, 1)]
    [InlineData("decide as before", 0, 1)]
    [InlineData("report", 1, 2)]
    [InlineData("close", 0, 1)]
    [InlineData("recount", 0, 1)]
    public async Task GivenARepairStoppedAfterItsFirstBatch_WhenTheClaimIsWrittenNext_ThenTheRepairIsFinishedFirst(string next, int confirming, int reports)
    {
        // Arrange
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await StoppedRepairAsync(store);
        (await store.GetCountsAsync(report.ClaimId, Ct)).ShouldBe(new AttestationCounts(1, 0, 1, false), "the counts stay as they were until the last batch");

        // Act
        switch (next)
        {
            case "withdraw":
                (await store.TryWithdrawAsync(report.ClaimId, report.AgentId, report.AttestedAt, "s", Ct)).ShouldBe(AttestationWrite.Written);
                break;
            case "correct":
                (await store.TryCorrectAsync(report.ClaimId, report.AgentId, 1, new AttestationCorrection(report.Report, report.AttestedAt, "s"), Ct)).ShouldBe(AttestationWrite.Written);
                (await store.GetCountsAsync(report.ClaimId, Ct)).ShouldBe(new AttestationCounts(0, 0, 1, false));
                await store.DecideAsync(report.ClaimId, report.AgentId, true, 0, Ct);
                break;
            case "decide":
                await store.DecideAsync(report.ClaimId, report.AgentId, true, 0, Ct);
                break;
            case "decide as before":
                await store.DecideAsync(report.ClaimId, report.AgentId, false, -1, Ct);
                break;
            case "report":
                await AlsoReportedAsync(store, report with { AgentId = Samples.NewId(), OwnerId = Samples.NewId() });
                break;
            case "close":
                (await store.CloseAsync(report.ClaimId, Ct)).ShouldBeTrue();
                break;
            default:
                (await store.RecountAsync(report.ClaimId, Ct)).ShouldBeTrue();
                break;
        }

        // Assert
        (await store.GetCountsAsync(report.ClaimId, Ct)).ShouldBe(new AttestationCounts(confirming, 0, reports, next == "close"));
        await ShouldTallyAsync(report, next == "report" ? 0 : confirming);
        (await TalliesAsync(report.ClaimId)).ShouldBe(confirming);
        (await UnfinishedAsync(report.ClaimId)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenARepairStoppedAfterItsFirstBatch_WhenTheClosureIsStoppedToo_ThenTheClaimIsClosedAndTheRepairStillOwed()
    {
        // Arrange
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await StoppedRepairAsync(store);
        RequestProbe probe = StopAt(transaction: 2);

        // Act: the closure is the first transaction, before any repair.
        await Should.ThrowAsync<StoppedException>(() => new AzureAttestationStore(probe.Tables(fixture)).CloseAsync(report.ClaimId, Ct));

        // Assert
        (await store.TryAddAsync(report with { AgentId = Samples.NewId() }, true, 0, Ct)).ShouldBe(AttestationWrite.Closed);
        (await store.GetCountsAsync(report.ClaimId, Ct)).ShouldBe(new AttestationCounts(1, 0, 1, true));
        (await UnfinishedAsync(report.ClaimId)).ShouldBe(true);

        // Act: the verdict is applied again.
        bool attested = await store.CloseAsync(report.ClaimId, Ct);

        // Assert
        attested.ShouldBeTrue();
        (await store.GetCountsAsync(report.ClaimId, Ct)).ShouldBe(new AttestationCounts(0, 0, 1, true));
        (await TalliesAsync(report.ClaimId)).ShouldBe(0);
        (await UnfinishedAsync(report.ClaimId)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenARepairMarkedAsUnfinishedWithNothingLeftToCorrect_WhenTheClaimIsRecounted_ThenOnlyTheMarkIsRemoved()
    {
        // Arrange
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        TableEntity counts = await fixture.Tables.Attestations.GetEntityAsync<TableEntity>(report.ClaimId.ToString(), "~n", cancellationToken: Ct);
        TableEntity marked = new(counts) { ["u"] = true };
        await fixture.Tables.Attestations.UpdateEntityAsync(marked, ETag.All, TableUpdateMode.Replace, Ct);

        // Act
        bool recounted = await store.RecountAsync(report.ClaimId, Ct);

        // Assert
        recounted.ShouldBeTrue();
        TableEntity after = await fixture.Tables.Attestations.GetEntityAsync<TableEntity>(report.ClaimId.ToString(), "~n", cancellationToken: Ct);
        TableOperations.SameContent(after, counts).ShouldBeTrue();
    }

    [Fact]
    public async Task GivenARepairOfOneBatch_WhenItRuns_ThenItIsNeverMarkedAsUnfinished()
    {
        // Arrange: the state lost, so there is one row to correct, one tally to remove and the counts.
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        await fixture.Tables.Attestations.DeleteEntityAsync(report.ClaimId.ToString(), $"~s:{report.AgentId}", ETag.All, Ct);
        RequestProbe probe = new();

        // Act
        bool recounted = await new AzureAttestationStore(probe.Tables(fixture)).RecountAsync(report.ClaimId, Ct);

        // Assert: the only transaction left no mark.
        recounted.ShouldBeTrue();
        probe.Transactions.ShouldBe(1);
        (await store.GetCountsAsync(report.ClaimId, Ct)).ShouldBe(new AttestationCounts(0, 0, 1, false));
        (await UnfinishedAsync(report.ClaimId)).ShouldBeNull();
    }

    [Theory]
    [InlineData(false, 1, 1, false)]
    [InlineData(false, 1, 1, true)]
    [InlineData(true, 1, 0, true)]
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
    [InlineData("st", (int)AttestationStance.Dispute, false)]
    [InlineData("w", true, false)]
    [InlineData("ow", "00000000000AA", false)]
    [InlineData("st", (int)AttestationStance.Dispute, true)]
    [InlineData("w", true, true)]
    [InlineData("ow", "00000000000AA", true)]
    public async Task GivenAStateRowThatContradictsItsHistory_WhenTheClaimIsRecountedOrDecided_ThenItIsCorrectedFromTheHistory(string column, object wrong, bool decided)
    {
        // Arrange
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        TableClient table = fixture.Tables.Attestations;
        TableEntity row = await table.GetEntityAsync<TableEntity>(report.ClaimId.ToString(), $"~s:{report.AgentId}", cancellationToken: Ct);
        TableEntity right = new(row);
        row[column] = wrong;
        await table.UpdateEntityAsync(row, ETag.All, TableUpdateMode.Replace, Ct);

        // Act: each on its own, as either alone must correct it; the decision is the one stored already.
        if (decided)
        {
            await store.DecideAsync(report.ClaimId, report.AgentId, true, 0, Ct);
        }
        else
        {
            (await store.RecountAsync(report.ClaimId, Ct)).ShouldBeTrue();
        }

        // Assert
        TableEntity stored = await table.GetEntityAsync<TableEntity>(report.ClaimId.ToString(), $"~s:{report.AgentId}", cancellationToken: Ct);
        TableOperations.SameContent(stored, right).ShouldBeTrue();
        TableEntity tally = await table.GetEntityAsync<TableEntity>(report.ClaimId.ToString(), $"~o:{report.OwnerId}", cancellationToken: Ct);
        (tally.GetInt32("c"), tally.GetInt32("d")).ShouldBe((1, 0));
        (await store.GetCountsAsync(report.ClaimId, Ct)).ShouldBe(new AttestationCounts(1, 0, 1, false));
    }

    [Fact]
    public async Task GivenAnUncountedReportsLostStateDecidedDuringARecount_WhenTheRecountEnds_ThenTheReportIsStillCountedAsOne()
    {
        // Arrange: the counts are wrong too, so the recount has something to write.
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        await store.DecideAsync(report.ClaimId, report.AgentId, false, 1, Ct);
        TableClient table = fixture.Tables.Attestations;
        string partition = report.ClaimId.ToString();
        await table.DeleteEntityAsync(partition, $"~s:{report.AgentId}", ETag.All, Ct);
        TableEntity counts = await table.GetEntityAsync<TableEntity>(partition, "~n", cancellationToken: Ct);
        counts["pc"] = 3;
        await table.UpdateEntityAsync(counts, ETag.All, TableUpdateMode.Replace, Ct);
        TableEntity before = await table.GetEntityAsync<TableEntity>(partition, "~n", cancellationToken: Ct);
        ETag? decided = null;
        AzureAttestationStore raced = RacedStore(async () =>
        {
            await store.DecideAsync(report.ClaimId, report.AgentId, false, 1, Ct);
            decided = (await table.GetEntityAsync<TableEntity>(partition, "~n", cancellationToken: Ct)).Value.ETag;
        });

        // Act
        bool recounted = await raced.RecountAsync(report.ClaimId, Ct);

        // Assert
        recounted.ShouldBeTrue();
        decided.ShouldNotBeNull().ShouldNotBe(before.ETag, "a report that comes back to the states replaces the counts row, so the recount reads again");
        (await store.GetCountsAsync(report.ClaimId, Ct)).ShouldBe(new AttestationCounts(0, 0, 1, false));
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

    [Fact]
    public async Task GivenALostStateRow_WhenACorrectionIsStored_ThenTheRebuildsDecisionStillCountsTheReport()
    {
        // Arrange
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        await fixture.Tables.Attestations.DeleteEntityAsync(report.ClaimId.ToString(), $"~s:{report.AgentId}", ETag.All, Ct);

        // Act: generation 0 is that of an agent with no enforcement history.
        AttestationWrite corrected = await store.TryCorrectAsync(report.ClaimId, report.AgentId, 1, new AttestationCorrection(report.Report, report.AttestedAt, "s1"), Ct);
        await store.DecideAsync(report.ClaimId, report.AgentId, true, 0, Ct);
        AttestationCounts decided = await store.GetCountsAsync(report.ClaimId, Ct);
        await store.RecountAsync(report.ClaimId, Ct);

        // Assert: right before the recount, and unchanged by it.
        corrected.ShouldBe(AttestationWrite.Written);
        decided.ShouldBe(new AttestationCounts(1, 0, 1, false));
        (await store.GetCountsAsync(report.ClaimId, Ct)).ShouldBe(new AttestationCounts(1, 0, 1, false));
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

    // A counted report whose state and tallies were damaged, and a repair stopped before its second batch of three: the
    // first restored the state, undecided, so it agrees with the history beside counts and a tally that are still wrong.
    private async Task<Attestation> StoppedRepairAsync(AzureAttestationStore store)
    {
        Attestation report = await ReportedAsync(store);
        await AddFalseTalliesAsync(report.ClaimId);
        await fixture.Tables.Attestations.DeleteEntityAsync(report.ClaimId.ToString(), $"~s:{report.AgentId}", ETag.All, Ct);
        await Should.ThrowAsync<StoppedException>(() => new AzureAttestationStore(StopAt(transaction: 2).Tables(fixture)).RecountAsync(report.ClaimId, Ct));
        TableEntity state = await fixture.Tables.Attestations.GetEntityAsync<TableEntity>(report.ClaimId.ToString(), $"~s:{report.AgentId}", cancellationToken: Ct);
        (state.GetString("ow"), state.GetInt64("g")).ShouldBe((report.OwnerId.ToString(), -1L));
        return report;
    }

    // Stops the process, as it were, right before a transaction.
    private static RequestProbe StopAt(int transaction) => new((_, transactions) => transactions == transaction, () => throw new StoppedException());

    private async Task<int> TalliesAsync(QxId claim) =>
        await fixture.Tables.Attestations.QueryAsync<TableEntity>(TableClient.CreateQueryFilter($"PartitionKey eq {claim.ToString()} and RowKey ge {"~o:"} and RowKey lt {"~o;"}"), cancellationToken: Ct).CountAsync(Ct);

    private async Task<bool?> UnfinishedAsync(QxId claim) =>
        (await fixture.Tables.Attestations.GetEntityAsync<TableEntity>(claim.ToString(), "~n", cancellationToken: Ct)).Value.GetBoolean("u");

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
