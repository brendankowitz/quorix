// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure;
using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Stores;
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
}
