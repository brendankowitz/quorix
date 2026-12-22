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
    }

    [Theory]
    [InlineData("st", (int)AttestationStance.Dispute)]
    [InlineData("w", true)]
    [InlineData("ow", "00000000000AA")]
    public async Task GivenAStateRowThatContradictsItsHistory_WhenTheClaimIsRecounted_ThenItIsCorrectedFromTheHistory(string column, object wrong)
    {
        // Arrange
        AzureAttestationStore store = new(fixture.Tables);
        Attestation report = await ReportedAsync(store);
        TableClient table = fixture.Tables.Attestations;
        TableEntity row = await table.GetEntityAsync<TableEntity>(report.ClaimId.ToString(), $"~s:{report.AgentId}", cancellationToken: Ct);
        TableEntity right = new(row);
        row[column] = wrong;
        await table.UpdateEntityAsync(row, ETag.All, TableUpdateMode.Replace, Ct);

        // Act: the decision of a rebuild is not a newer one, so it changes nothing.
        await store.DecideAsync(report.ClaimId, report.AgentId, true, 0, Ct);
        bool recounted = await store.RecountAsync(report.ClaimId, Ct);

        // Assert
        recounted.ShouldBeTrue();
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
        await store.RecountAsync(report.ClaimId, Ct);

        // Assert
        corrected.ShouldBe(AttestationWrite.Written);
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

    // A store whose first transaction is preceded by another writer's, after everything it reads was read.
    private AzureAttestationStore RacedStore(Func<Task> other)
    {
        TableClientOptions options = new();
        options.AddPolicy(new BeforeFirstBatch(other), HttpPipelinePosition.PerCall);
        return new AzureAttestationStore(new StorageTables(new TableServiceClient(fixture.ConnectionString, options), fixture.Prefix));
    }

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

    private sealed class BeforeFirstBatch(Func<Task> other) : HttpPipelinePolicy
    {
        private Func<Task>? _other = other;

        public override void Process(HttpMessage message, ReadOnlyMemory<HttpPipelinePolicy> pipeline) => throw new NotSupportedException();

        public override async ValueTask ProcessAsync(HttpMessage message, ReadOnlyMemory<HttpPipelinePolicy> pipeline)
        {
            if (message.Request.Uri.Path.EndsWith("$batch", StringComparison.Ordinal) && Interlocked.Exchange(ref _other, null) is { } run)
            {
                await run();
            }

            await ProcessNextAsync(message, pipeline);
        }
    }
}
