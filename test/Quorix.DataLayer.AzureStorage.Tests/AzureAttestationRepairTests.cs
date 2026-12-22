// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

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

        // Act
        foreach (QxId agent in agents)
        {
            (await store.DecideAsync(claim, agent, true, 1, Ct)).ShouldNotBeNull();
        }

        bool recounted = await store.RecountAsync(claim, Ct);

        // Assert
        recounted.ShouldBeTrue();
        right.ShouldBe(new AttestationCounts(Owners - 2, 1, Owners, false));
        (await store.GetCountsAsync(claim, Ct)).ShouldBe(right);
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
