// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure;
using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Stores;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.DataLayer.Testing;
using Quorix.Domain.Nodes;

namespace Quorix.DataLayer.AzureStorage.Tests;

/// <summary>A proposal that stops between its two rows (the pointer from the node ID, then the listing).</summary>
public sealed class AzureInstrumentCrashTests(AzuriteFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenACrashAfterThePointerRow_WhenTheProposalIsRetried_ThenOnlyTheRetryIsListed()
    {
        // Arrange: the second request to the table, the listing row, fails.
        int requests = 0;
        (TableServiceClient faulty, _) = FaultPolicy.Client(fixture.ConnectionString, fixture.Prefix + TableNames.Instruments, () =>
        {
            if (++requests == 2)
            {
                throw new RequestFailedException(503, "Injected fault.");
            }
        });
        InstrumentRef key = InstrumentRef.Create("M" + Samples.NewId(), "BHP");
        ProposedInstrument lost = Proposal(key);
        ProposedInstrument retry = Proposal(key);
        AzureInstrumentStore healthy = new(fixture.Tables);

        // Act
        await Should.ThrowAsync<RequestFailedException>(() => new AzureInstrumentStore(new StorageTables(faulty, fixture.Prefix)).AddAsync(lost, Ct));
        bool pointerWritten = (await fixture.Tables.Instruments.GetEntityIfExistsAsync<TableEntity>(lost.Node.ToString(), "head", cancellationToken: Ct)).HasValue;
        ProposedInstrument? afterCrash = await healthy.GetByIdAsync(lost.Id, Ct);
        ProposedInstrument? listedAfterCrash = await healthy.GetAsync(key, Ct);
        ProposedInstrument stored = await healthy.AddAsync(retry, Ct);

        // Assert
        pointerWritten.ShouldBeTrue();
        afterCrash.ShouldBeNull();
        listedAfterCrash.ShouldBeNull();
        stored.ShouldBe(retry);
        (await healthy.GetByIdAsync(lost.Id, Ct)).ShouldBeNull();
        (await healthy.GetByIdAsync(retry.Id, Ct)).ShouldBe(retry);
    }

    private static ProposedInstrument Proposal(InstrumentRef key) =>
        new(Samples.NewId(), key, AssetClass.Equity, "AUD", "BHP Group", Samples.NewId(), Samples.NewId(), Samples.Now);
}
