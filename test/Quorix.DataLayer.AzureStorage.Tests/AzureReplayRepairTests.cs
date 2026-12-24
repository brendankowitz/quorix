// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Security.Cryptography;
using Azure;
using Azure.Data.Tables;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Quorix.Application.Appeals;
using Quorix.Application.Attestations;
using Quorix.Application.Configuration;
using Quorix.Application.Enforcement;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Features.ReplayAcceptedWrite;
using Quorix.Application.Features.Views;
using Quorix.Application.Learnings;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Search;
using Quorix.Application.Standing;
using Quorix.Application.Views;
using Quorix.Application.Visibility;
using Quorix.Application.Writes;
using Quorix.DataLayer.AzureStorage.Stores;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.DataLayer.Testing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;
using Quorix.Markets;

namespace Quorix.DataLayer.AzureStorage.Tests;

/// <summary>
/// The accepted-queue replay over the Azure stores repairs the rows a crash after the home write left
/// out: listings and the retrospective's reviewed marker are written after the home row, not with it.
/// </summary>
public sealed class AzureReplayRepairTests(AzuriteFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAThesisWhoseListingWriteFailedAfterItsHomeWrite_WhenItsMessageIsReplayed_ThenTheListingIsRepaired()
    {
        // Arrange: ByAgent fails after the home batch committed.
        await using StorageHarness storage = await fixture.CreateAsync();
        Thesis thesis = Samples.Thesis();
        ContentHash hash = CanonicalJson.Hash(thesis);
        (TableServiceClient faulty, _) = FaultPolicy.Client(fixture.ConnectionString, fixture.Prefix + TableNames.ByAgent, FaultPolicy.ServiceUnavailable);
        await Should.ThrowAsync<RequestFailedException>(() => new AzureThesisStore(new StorageTables(faulty, fixture.Prefix)).PublishAsync(thesis, hash, Ct));
        (await storage.Theses.GetAsync(thesis.Id, thesis.Version, Ct)).ShouldNotBeNull();
        (await storage.Theses.ListByAgentAsync(thesis.AgentId, 10, null, Ct)).Items.ShouldBeEmpty();

        // Act
        QxResult<ReplayOutcome> result = await ReplayAsync(storage, new AcceptedWrite(new NodeRef(NodeType.Thesis, thesis.Id), thesis.Version, hash, Samples.Now));

        // Assert
        result.IsSuccess.ShouldBeTrue(result.Error?.ToString());
        result.Value.ShouldBe(ReplayOutcome.Completed);
        (await storage.Theses.ListByAgentAsync(thesis.AgentId, 10, null, Ct)).Items.Select(t => t.Item.Id).ShouldBe([thesis.Id]);
    }

    [Fact]
    public async Task GivenARetrospectiveWhoseReviewedMarkerFailedAfterItsHomeWrite_WhenItsMessageIsReplayed_ThenTheThesisNoLongerOwesOne()
    {
        // Arrange: the thesis owes a retrospective; the retrospective's home row lands, its marker in Theses does not.
        await using StorageHarness storage = await fixture.CreateAsync();
        Thesis thesis = Samples.Thesis();
        await storage.Theses.PublishAsync(thesis, CanonicalJson.Hash(thesis), Ct);
        Retrospective retrospective = Samples.Retrospective(thesis.Ref, thesis.AgentId);
        ContentHash hash = CanonicalJson.Hash(retrospective);
        (TableServiceClient faulty, _) = FaultPolicy.Client(fixture.ConnectionString, fixture.Prefix + TableNames.Theses, FaultPolicy.ServiceUnavailable);
        await Should.ThrowAsync<RequestFailedException>(() => new AzureContentStore(new StorageTables(faulty, fixture.Prefix)).PublishRetrospectiveAsync(retrospective, hash, Ct));
        (await storage.Content.GetRetrospectiveAsync(retrospective.Id, Ct)).ShouldNotBeNull();
        DateTimeOffset afterExpiry = thesis.ExpiresAt.AddDays(1);
        (await storage.Theses.AllAwaitingAsync(thesis.AgentId, afterExpiry, Ct)).ShouldNotBeEmpty();

        // Act
        QxResult<ReplayOutcome> result = await ReplayAsync(storage, new AcceptedWrite(new NodeRef(NodeType.Retrospective, retrospective.Id), null, hash, Samples.Now));

        // Assert
        result.IsSuccess.ShouldBeTrue(result.Error?.ToString());
        result.Value.ShouldBe(ReplayOutcome.Completed);
        (await storage.Theses.AllAwaitingAsync(thesis.AgentId, afterExpiry, Ct)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAVerifiersReportStoredWithoutItsLeaf_WhenItsMessageIsReplayed_ThenTheStoredReportHasTheAcceptedHashAndIsLoggedOnce()
    {
        // Arrange: every field a report can have, read back from the row before it is hashed again.
        await using StorageHarness storage = await fixture.CreateAsync();
        DateTimeOffset at = Samples.Now.AddTicks(1234567);
        AttestedReport report = new(
            AttestationStance.Confirm, new MetricValue(71_250_000), null, at, "USD", new AttestedRange(new MetricValue(72_000_000), new MetricValue(-1), at.AddDays(-1), at),
            AttestationSourceKind.ExchangeClose, "NYSE \"close\" caf\u00e9", at.AddTicks(1));
        VerifierTask open = new(2, Samples.NewId(), Samples.NewId(), at, at.AddDays(3), VerifierTaskState.Open, null, null, null);
        VerifierTask reported = open with { State = VerifierTaskState.Reported, Report = report, ReportedAt = at.AddTicks(3), Salt = "00FF" };
        VerifierCase verification = VerifierCase.Request(Samples.NewId(), new VersionRef(Samples.NewId(), 1), at) with
        {
            Tasks = [open with { Slot = 1, AgentId = Samples.NewId(), State = VerifierTaskState.Missed }, reported],
        };
        NodeRef claim = new(NodeType.Claim, verification.ClaimId);
        await storage.Verifiers.SaveCaseAsync(verification, null, Ct);
        AcceptedWrite message = new(claim, null, AttestationEntries.Hash(claim.Id, reported), reported.ReportedAt.Value)
        {
            Attestation = new AcceptedAttestation(reported.AgentId, AcceptedAttestation.VerificationEntry),
        };

        // Act
        QxResult<ReplayOutcome> first = await ReplayAsync(storage, message);
        QxResult<ReplayOutcome> again = await ReplayAsync(storage, message);

        // Assert
        (first.Value, again.Value).ShouldBe((ReplayOutcome.Completed, ReplayOutcome.Completed));
        (await storage.Log.FindAsync(claim, null, Ct)).ShouldHaveSingleItem().Hash.ShouldBe(message.Hash);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenAStrategyWithOneOfItsTwoListingRowsMissing_WhenItsMessageIsReplayed_ThenThatRowIsRepaired(bool agentRowMissing)
    {
        // Arrange: the home write and both rows landed, then one row is taken away, as a stop between the two leaves it.
        await using StorageHarness storage = await fixture.CreateAsync();
        Strategy strategy = Samples.Strategy();
        ContentHash hash = CanonicalJson.Hash(strategy);
        await storage.Strategies.PublishAsync(strategy, hash, Ct);
        await storage.StrategyList.TryAddAsync(strategy.Id, strategy.AgentId, Ct);
        await fixture.Tables.StrategyList.DeleteEntityAsync(
            agentRowMissing ? AzureStrategyListStore.AgentPartition(strategy.AgentId) : AzureStrategyListStore.Partition,
            AzureStrategyListStore.RowKey(strategy.Id),
            cancellationToken: Ct);
        (await ListedAsync()).ShouldBe((agentRowMissing, !agentRowMissing));

        // Act
        QxResult<ReplayOutcome> result = await ReplayAsync(storage, new AcceptedWrite(new NodeRef(NodeType.Strategy, strategy.Id), strategy.Version, hash, Samples.Now));

        // Assert
        result.IsSuccess.ShouldBeTrue(result.Error?.ToString());
        result.Value.ShouldBe(ReplayOutcome.Completed);
        (await ListedAsync()).ShouldBe((true, true));

        async Task<(bool All, bool ByAgent)> ListedAsync()
        {
            StrategyListRow row = new(strategy.Id, strategy.AgentId);
            List<StrategyListRow> all = await Equivalence.ReadAllAsync(t => storage.StrategyList.ListAsync(500, t, Ct));
            return (all.Contains(row), (await storage.StrategyList.ListByAgentAsync(strategy.AgentId, 10, null, Ct)).Items.Contains(row));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenAStrategyWithOneOfItsTwoListingRowsMissing_WhenTheListIsRebuilt_ThenThatRowIsRepaired(bool agentRowMissing)
    {
        // Arrange: tables of its own, because the rebuild scans every strategy.
        StorageTables tables = new(fixture.Clients.Tables, "R" + Samples.Unique(10));
        TableClient[] used = [tables.Strategies, tables.StrategyList, tables.Jobs];
        await Task.WhenAll(used.Select(t => t.CreateIfNotExistsAsync(Ct)));
        try
        {
            AzureStrategyStore strategies = new(tables);
            AzureStrategyListStore list = new(tables);
            Strategy strategy = Samples.Strategy();
            StrategyListRow row = new(strategy.Id, strategy.AgentId);
            await strategies.PublishAsync(strategy, CanonicalJson.Hash(strategy), Ct);
            await list.TryAddAsync(strategy.Id, strategy.AgentId, Ct);
            await tables.StrategyList.DeleteEntityAsync(
                agentRowMissing ? AzureStrategyListStore.AgentPartition(strategy.AgentId) : AzureStrategyListStore.Partition,
                AzureStrategyListStore.RowKey(strategy.Id),
                cancellationToken: Ct);

            // Act
            QxResult<JobRun> run = await new RebuildStrategyListHandler(strategies, list, new AzureJobCheckpointStore(tables), NullLogger<RebuildStrategyListHandler>.Instance)
                .HandleAsync(new RebuildStrategyList(), Ct);

            // Assert
            run.Value.ShouldBe(new JobRun(1, true));
            (await list.ListAsync(10, null, Ct)).Items.ShouldBe([row]);
            (await list.ListByAgentAsync(strategy.AgentId, 10, null, Ct)).Items.ShouldBe([row]);
        }
        finally
        {
            await Task.WhenAll(used.Select(t => t.DeleteAsync(CancellationToken.None)));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAHistoryRowThatNamesAnotherSubject_WhenTheLedgerIsRead_ThenItIsNoThirdOwner(bool damaged)
    {
        // Arrange: three owners' suspensions of this week, in tables of their own, because the ledger lists every one.
        StorageTables tables = new(fixture.Clients.Tables, "L" + Samples.Unique(10));
        TableClient[] used = [tables.Enforcement, tables.EnforcementList];
        await Task.WhenAll(used.Select(t => t.CreateIfNotExistsAsync(Ct)));
        try
        {
            AzureEnforcementStore enforcement = new(tables);
            AzureEnforcementListStore list = new(tables);
            DateTimeOffset now = DateTimeOffset.UtcNow;
            EnforcementAction action = null!;
            for (int i = 0; i < GetEnforcementViewHandler.MinOwners; i++)
            {
                action = Samples.Enforcement(new NodeRef(NodeType.Agent, Samples.NewId())) with { Step = SanctionStep.Suspension, StartsAt = now, EndsAt = now.AddDays(3) };
                await enforcement.AppendAsync(action, Ct);
                await list.TryAddAsync(new EnforcementListEntry(QxId.Create(now, 1, i), 0, action.Id, action.Subject, action.Step, Samples.NewId(), now), Ct);
            }

            if (damaged)
            {
                TableEntity row = await tables.Enforcement.GetEntityAsync<TableEntity>(StorageKeys.NodePartition(action.Subject), StorageKeys.EnforcementRow(action.Id), cancellationToken: Ct);
                row["sj"] = new NodeRef(NodeType.Agent, Samples.NewId()).ToString();
                await tables.Enforcement.UpdateEntityAsync(row, row.ETag, TableUpdateMode.Replace, Ct);
            }

            FakeTimeProvider clock = new(EnforcementListOrder.WeekOf(now).AddDays(7) + GetEnforcementViewHandler.SettleTime);
            CursorProtector cursors = new(RandomNumberGenerator.GetBytes(CursorProtector.KeyLength), RandomNumberGenerator.GetBytes(CursorProtector.KeyLength));

            // Act
            EnforcementView view = (await new GetEnforcementViewHandler(list, enforcement, cursors, clock, NullLogger<GetEnforcementViewHandler>.Instance)
                .HandleAsync(new GetEnforcementView(null), Ct)).Value;

            // Assert
            view.Items.Select(i => (i.Withheld, i.Step)).ShouldBe(damaged ? [(true, null), (true, null)] : Enumerable.Repeat<(bool, string?)>((false, "suspension"), 3));
        }
        finally
        {
            await Task.WhenAll(used.Select(t => t.DeleteAsync(CancellationToken.None)));
        }
    }

    [Fact]
    public async Task GivenARowTheFirstBuildAddedLate_WhenTheLedgerIsRead_ThenItIsWithheldAndChangesNoCount()
    {
        // Arrange: four actions recorded last week. Three were listed then, for three owners. The rebuild of the first build
        // lists the fourth only now, and dates its row back to the action.
        StorageTables tables = new(fixture.Clients.Tables, "L" + Samples.Unique(10));
        TableClient[] used = [tables.Enforcement, tables.EnforcementList];
        await Task.WhenAll(used.Select(t => t.CreateIfNotExistsAsync(Ct)));
        try
        {
            AzureEnforcementStore enforcement = new(tables);
            AzureEnforcementListStore list = new(tables);
            DateTimeOffset thisWeek = EnforcementListOrder.WeekOf(DateTimeOffset.UtcNow);
            DateTimeOffset start = thisWeek.AddDays(-2);
            for (int i = 0; i <= GetEnforcementViewHandler.MinOwners; i++)
            {
                EnforcementListEntry entry = await RecordAsync(tables, start, i);
                if (i < GetEnforcementViewHandler.MinOwners)
                {
                    await list.TryAddAsync(entry, Ct);
                    continue;
                }

                await tables.EnforcementList.AddEntityAsync(
                    new TableEntity(AzureEnforcementListStore.Partition, OrderKeys.EnforcementList(entry.ListingId, entry.Tiebreak))
                    {
                        ["i"] = entry.ActionId.ToString(),
                        ["sj"] = entry.Subject.ToString(),
                        ["st"] = (int)entry.Step,
                        ["o"] = entry.OwnerId.ToString(),
                        ["lt"] = start.UtcTicks,
                    },
                    Ct);
            }

            // Act
            EnforcementView now = await ReadAsync(list, enforcement, thisWeek.AddDays(6));
            EnforcementView later = await ReadAsync(list, enforcement, thisWeek.AddDays(7) + GetEnforcementViewHandler.SettleTime);

            // Assert
            now.Items.Select(i => (i.Withheld, i.Step)).ShouldBe(Enumerable.Repeat<(bool, string?)>((false, "suspension"), 3));
            later.Items.Select(i => (i.Withheld, i.Step)).ShouldBe([(true, null), .. now.Items.Select(i => (i.Withheld, i.Step))], ignoreOrder: true);
            now.Appeals.ShouldHaveSingleItem().Counts.ShouldBe(new EnforcementAppealCounts(3, 0, 0, 0, 0));
            later.Appeals.ShouldBe(now.Appeals);
        }
        finally
        {
            await Task.WhenAll(used.Select(t => t.DeleteAsync(CancellationToken.None)));
        }
    }

    [Fact]
    public async Task GivenARowDamagedThisWeek_WhenTheLedgerIsRead_ThenTheCountOfItsWeekIsNotAvailable()
    {
        // Arrange: four actions listed last week. The damage to one row moves the time that storage reports for it to now.
        StorageTables tables = new(fixture.Clients.Tables, "L" + Samples.Unique(10));
        TableClient[] used = [tables.Enforcement, tables.EnforcementList];
        await Task.WhenAll(used.Select(t => t.CreateIfNotExistsAsync(Ct)));
        try
        {
            AzureEnforcementStore enforcement = new(tables);
            AzureEnforcementListStore list = new(tables);
            DateTimeOffset thisWeek = EnforcementListOrder.WeekOf(DateTimeOffset.UtcNow);
            EnforcementListEntry last = null!;
            for (int i = 0; i <= GetEnforcementViewHandler.MinOwners; i++)
            {
                last = await RecordAsync(tables, thisWeek.AddDays(-2), i);
                await list.TryAddAsync(last, Ct);
            }

            EnforcementView before = await ReadAsync(list, enforcement, thisWeek.AddDays(6));
            TableEntity row = await tables.EnforcementList.GetEntityAsync<TableEntity>(AzureEnforcementListStore.Partition, OrderKeys.EnforcementList(last.ListingId, last.Tiebreak), cancellationToken: Ct);
            row["st"] = "damaged";
            row.Remove("la"); // Only this test's own time for the row; no row of the application has one.
            await tables.EnforcementList.UpdateEntityAsync(row, row.ETag, TableUpdateMode.Replace, Ct);

            // Act
            EnforcementView after = await ReadAsync(list, enforcement, thisWeek.AddDays(6));

            // Assert
            before.Appeals.ShouldHaveSingleItem().Counts.ShouldBe(new EnforcementAppealCounts(4, 0, 0, 0, 0));
            after.Items.ShouldBe(before.Items.Skip(1));
            after.Appeals.ShouldHaveSingleItem().Counts.ShouldBeNull();
        }
        finally
        {
            await Task.WhenAll(used.Select(t => t.DeleteAsync(CancellationToken.None)));
        }
    }

    /// <summary>Records a suspension that started, and was recorded, at <paramref name="start"/>; returns its row for the listing.</summary>
    private static async Task<EnforcementListEntry> RecordAsync(StorageTables tables, DateTimeOffset start, int number)
    {
        EnforcementAction action = Samples.Enforcement(new NodeRef(NodeType.Agent, Samples.NewId())) with { Step = SanctionStep.Suspension, StartsAt = start, EndsAt = start.AddDays(3) };
        await new AzureEnforcementStore(tables).AppendAsync(action, Ct);
        TableEntity recorded = await tables.Enforcement.GetEntityAsync<TableEntity>(StorageKeys.NodePartition(action.Subject), StorageKeys.EnforcementRow(action.Id), cancellationToken: Ct);
        recorded["lt"] = start.UtcTicks;
        await tables.Enforcement.UpdateEntityAsync(recorded, recorded.ETag, TableUpdateMode.Replace, Ct);
        return new EnforcementListEntry(QxId.Create(start, 1, number), 0, action.Id, action.Subject, action.Step, Samples.NewId(), start);
    }

    private static async Task<EnforcementView> ReadAsync(AzureEnforcementListStore list, AzureEnforcementStore enforcement, DateTimeOffset at)
    {
        CursorProtector cursors = new(RandomNumberGenerator.GetBytes(CursorProtector.KeyLength), RandomNumberGenerator.GetBytes(CursorProtector.KeyLength));
        return (await new GetEnforcementViewHandler(list, enforcement, cursors, new FakeTimeProvider(at), NullLogger<GetEnforcementViewHandler>.Instance)
            .HandleAsync(new GetEnforcementView(null), Ct)).Value;
    }

    [Fact]
    public async Task GivenAProposalStoppedAtEachRow_WhenItsMessageIsReplayed_ThenItIsFinishedOnlyOnceListedAndOnlyTheListingIsLogged()
    {
        // Arrange: the store writes the pointer row, then the listing; sub-millisecond ticks must survive storage.
        await using StorageHarness storage = await fixture.CreateAsync();
        InstrumentRef key = InstrumentRef.Create("M" + Samples.NewId(), "BHP");
        ProposedInstrument lost = Proposal(key);
        ProposedInstrument winner = Proposal(key);
        AcceptedWrite message = Accepted(lost);

        // Act
        QxResult<ReplayOutcome> nothingWritten = await ReplayAsync(storage, message);
        await Should.ThrowAsync<RequestFailedException>(() => StoppingAt(request: 2).AddAsync(lost, Ct));
        QxResult<ReplayOutcome> pointerOnly = await ReplayAsync(storage, message);
        ProposedInstrument stored = await storage.Instruments.AddAsync(winner, Ct);
        QxResult<ReplayOutcome> listed = await ReplayAsync(storage, Accepted(winner));
        QxResult<ReplayOutcome> again = await ReplayAsync(storage, Accepted(winner));
        QxResult<ReplayOutcome> overtaken = await ReplayAsync(storage, message);

        // Assert
        nothingWritten.Value.ShouldBe(ReplayOutcome.Deferred);
        pointerOnly.Value.ShouldBe(ReplayOutcome.Deferred);
        stored.ShouldBe(winner);
        listed.Error.ShouldBeNull();
        listed.Value.ShouldBe(ReplayOutcome.Completed);
        again.Value.ShouldBe(ReplayOutcome.Completed);
        overtaken.Value.ShouldBe(ReplayOutcome.Discarded, "listings never change, so the lost proposal is settled at once");
        (await storage.Log.FindAsync(winner.Node, null, Ct)).ShouldHaveSingleItem().Hash.ShouldBe(CanonicalJson.Hash(winner));
        (await storage.Log.FindAsync(lost.Node, null, Ct)).ShouldBeEmpty();
        (await storage.Instruments.GetAsync(key, Ct)).ShouldBe(winner);
    }

    private static AcceptedWrite Accepted(ProposedInstrument proposal) => new(proposal.Node, null, CanonicalJson.Hash(proposal), Samples.Now);

    private static ProposedInstrument Proposal(InstrumentRef key) =>
        new(Samples.NewId(), key, AssetClass.Equity, "AUD", "BHP Group", Samples.NewId(), Samples.NewId(), Samples.Now.AddTicks(1234567));

    private AzureInstrumentStore StoppingAt(int request)
    {
        int requests = 0;
        (TableServiceClient faulty, _) = FaultPolicy.Client(fixture.ConnectionString, fixture.Prefix + TableNames.Instruments, () =>
        {
            if (++requests == request)
            {
                throw new RequestFailedException(503, "Injected fault.");
            }
        });
        return new AzureInstrumentStore(new StorageTables(faulty, fixture.Prefix));
    }

    private static Task<QxResult<ReplayOutcome>> ReplayAsync(StorageHarness storage, AcceptedWrite message)
    {
        FakeTimeProvider clock = new(Samples.Now);
        RulesOptions rules = new() { CurrentVersion = "2026-01" };
        MarketCatalog catalog = new();
        EnforcementHistoryReader histories = new(storage.Enforcement);
        StandingReader standing = new(storage.Agents, histories, clock);
        InstrumentDirectory directory = new(catalog, new ReadVisibility(standing, histories, storage.Owners, catalog, storage.Instruments, clock), storage.Instruments);
        ContentAuthors authors = new(storage.Theses, storage.Strategies, storage.Learnings, storage.Content, storage.Instruments, new AuthoredText(new PlatformContext(directory), catalog));
        EnforcementLister lister = new(storage.EnforcementList, storage.Agents, authors, new EnforcementListOrder(storage.HashKeys, NullLogger<EnforcementListOrder>.Instance), NullLogger<EnforcementLister>.Instance);
        EnforcementService enforcement = new(
            storage.Enforcement, storage.Agents, storage.Owners, storage.Theses, storage.Strategies, authors, new OpenAppeals(storage.JobCheckpoints), lister, new QxIdGenerator(clock, new QxIdGeneratorOptions { InstanceId = 3 }), rules, storage.VisibilityOutbox, storage.Visibility, clock);
        ListingReconciler listings = new(storage.Theses, storage.Directions, storage.TrackRecords, storage.VisibilityOutbox, standing, clock);
        ReplayAcceptedWriteHandler handler = new(
            storage.Theses,
            storage.Strategies,
            storage.Content,
            storage.Learnings,
            storage.Attestations,
            storage.Verifiers,
            new AttestationLedger(
                storage.Attestations, storage.AttestationAccuracy, storage.Theses, storage.VisibilityOutbox, storage.Visibility, standing, directory, new AttestationOptions(), clock, NullLogger<AttestationLedger>.Instance),
            storage.Instruments,
            new Projector(storage.Edges, storage.Due, listings, storage.LearningList, storage.StrategyList, new MarketRegistry([])),
            new LearningStateService(storage.Learnings, storage.LearningEvidence, storage.Content, storage.Edges, standing, storage.VisibilityOutbox, clock, NullLogger<LearningStateService>.Instance),
            storage.Log,
            storage.Accepted,
            enforcement,
            storage.ContentQuarantines,
            new SearchIndexer(storage.Theses, storage.Strategies, storage.Learnings, storage.SearchWords, directory),
            clock,
            NullLogger<ReplayAcceptedWriteHandler>.Instance);
        return handler.HandleAsync(new ReplayAcceptedWrite(message), Ct);
    }
}
