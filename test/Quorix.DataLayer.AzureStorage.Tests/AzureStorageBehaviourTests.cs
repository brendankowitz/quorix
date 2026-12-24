// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Security.Cryptography;
using Azure.Data.Tables;
using Azure.Storage.Queues;
using Azure.Storage.Queues.Models;
using Quorix.DataLayer.AzureStorage.Queues;
using Quorix.DataLayer.AzureStorage.Stores;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.DataLayer.Testing;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Network;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.DataLayer.AzureStorage.Tests;

/// <summary>Behaviour only the Azure implementation has: real transactions, raw property names and the poison queue.</summary>
public sealed class AzureStorageBehaviourTests(AzuriteFixture fixture)
{
    private static readonly HashSet<string> SystemProperties = ["PartitionKey", "RowKey", "Timestamp", "odata.etag"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAnAccountOnWhichTheRebuildNeverFinished_WhenAsked_ThenItsCasesAreNotAllLinked()
    {
        // A table of its own: the mark is one row for the whole account, and other tests set it.
        StorageTables tables = new(fixture.Clients.Tables, fixture.Prefix + "l" + Guid.NewGuid().ToString("N")[..8]);
        await tables.ReportCases.CreateAsync(Ct);
        try
        {
            AzureReportCaseStore store = new(tables);

            bool before = await store.AllLinkedAsync(Ct);
            await store.MarkAllLinkedAsync(Ct);

            (before, await store.AllLinkedAsync(Ct)).ShouldBe((false, true));
        }
        finally
        {
            await tables.ReportCases.DeleteAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task GivenAFailingEntityInsideThePublishBatch_WhenPublishing_ThenNothingOfTheVersionIsStored()
    {
        // INV-12: inject a failure inside the transaction by planting one of the claim rows first.
        AzureThesisStore store = new(fixture.Tables);
        Thesis thesis = Samples.Thesis(claims: 3);
        string partition = StorageKeys.ObjectPartition(thesis.Id);
        await fixture.Tables.Theses.AddEntityAsync(new TableEntity(partition, StorageKeys.ClaimRow(1, 1)) { ["i"] = "planted" }, Ct);

        await Should.ThrowAsync<TableTransactionFailedException>(() => store.PublishAsync(thesis, Samples.Hash("v1"), Ct));

        List<string> rows = await RowKeysAsync(fixture.Tables.Theses, partition);
        rows.ShouldBe([StorageKeys.ClaimRow(1, 1)]);
        (await store.GetAsync(thesis.Id, null, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenTokensFromBeforeTheLedger_WhenOneIsRevoked_ThenTheLedgerIsSeededWithoutItAndItsPlaceIsFree()
    {
        // Arrange: three tokens, then the ledger removed, as for an agent whose tokens predate it.
        AzureAccessTokenStore store = new(fixture.Tables);
        QxId agent = Samples.NewId();
        AccessTokenRecord[] held = [.. Enumerable.Range(0, 3).Select(_ => LegacyToken(agent))];
        foreach (AccessTokenRecord token in held)
        {
            (await store.TryAddAsync(token, 3, Samples.Now, Ct)).ShouldBeTrue();
        }

        string partition = StorageKeys.ObjectPartition(agent);
        await fixture.Tables.AccessTokens.DeleteEntityAsync(partition, AzureAccessTokenStore.LedgerRow, cancellationToken: Ct);

        // Act
        bool removed = await store.TryRemoveAsync(agent, held[0].TokenHash, Ct);
        TableEntity? ledger = await fixture.Tables.AccessTokens.GetAsync(partition, AzureAccessTokenStore.LedgerRow, Ct);
        bool freed = await store.TryAddAsync(LegacyToken(agent), 3, Samples.Now, Ct);
        bool full = await store.TryAddAsync(LegacyToken(agent), 3, Samples.Now, Ct);

        // Assert
        removed.ShouldBeTrue();
        ledger.ShouldNotBeNull("the revocation seeds the ledger");
        ledger.GetString("e")!.Split(' ').Length.ShouldBe(2, "it counts the two tokens left, not the revoked one");
        (freed, full).ShouldBe((true, false));
    }

    [Fact]
    public async Task GivenTokensFromBeforeTheLedger_WhenRevocationsRaceIssuersSeedingIt_ThenNoRevokedTokenStaysCounted()
    {
        for (int round = 0; round < 20; round++)
        {
            // Arrange
            AzureAccessTokenStore store = new(fixture.Tables);
            QxId agent = Samples.NewId();
            AccessTokenRecord[] held = [.. Enumerable.Range(0, 4).Select(_ => LegacyToken(agent))];
            foreach (AccessTokenRecord token in held)
            {
                (await store.TryAddAsync(token, 4, Samples.Now, Ct)).ShouldBeTrue();
            }

            await fixture.Tables.AccessTokens.DeleteEntityAsync(StorageKeys.ObjectPartition(agent), AzureAccessTokenStore.LedgerRow, cancellationToken: Ct);

            // Act: every held token is revoked while issuers, each seeding the missing ledger, race for the places.
            Task<bool>[] removals = [.. held.Select(t => store.TryRemoveAsync(agent, t.TokenHash, Ct))];
            Task<bool>[] issues = [.. Enumerable.Range(0, 8).Select(_ => store.TryAddAsync(LegacyToken(agent), 4, Samples.Now, Ct))];
            bool[] removed = await Task.WhenAll(removals);
            bool[] issued = await Task.WhenAll(issues);
            int topUp = 0;
            while (await store.TryAddAsync(LegacyToken(agent), 4, Samples.Now, Ct))
            {
                topUp++;
            }

            // Assert: all four places came free; a revoked token still counted would leave fewer.
            removed.ShouldAllBe(r => r);
            (issued.Count(i => i) + topUp).ShouldBe(4, $"round {round}");
        }
    }

    private static AccessTokenRecord LegacyToken(QxId agent) =>
        new(agent, Samples.Hash(Samples.Unique()), "thumbprint", Guid.NewGuid(), AccessScopes.Read, Samples.Now, Samples.Now.AddMinutes(15), "https://api.test");

    [Fact]
    public async Task GivenABatchOverFourMebibytes_WhenPublishing_ThenItIsRejectedBeforeAnythingIsWritten()
    {
        // INV-12: 98 claims of ~30,000 characters fit the entity count but not the 4 MiB payload.
        AzureThesisStore store = new(fixture.Tables);
        string text = new('x', 30_000);
        Thesis thesis = Samples.Thesis(claims: 98) is var t
            ? t with { Claims = [.. t.Claims.Select(c => c with { Text = text })] }
            : throw new InvalidOperationException();

        await Should.ThrowAsync<ArgumentException>(() => store.PublishAsync(thesis, Samples.Hash("big"), Ct));

        (await RowKeysAsync(fixture.Tables.Theses, StorageKeys.ObjectPartition(thesis.Id))).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAnEntryRowWrittenBeforeItsSourceWasRecorded_WhenRead_ThenItNamesNoSource()
    {
        // Rows from before entries recorded their source hold only the time and the close.
        AzureThesisStore store = new(fixture.Tables);
        VersionRef thesis = new(Samples.NewId(), 1);
        await fixture.Tables.Theses.AddEntityAsync(
            new TableEntity(StorageKeys.ObjectPartition(thesis.Id), StorageKeys.EntryRow(thesis.Version)) { ["at"] = Samples.Now.UtcTicks, ["c"] = 61_250_000L },
            Ct);

        StampedEntry read = (await store.GetEntryAsync(thesis, Ct)).ShouldNotBeNull();

        read.ShouldBe(new StampedEntry(new PriceObservation(Samples.Now, new Price(61_250_000)), null));
    }

    [Fact]
    public async Task GivenAClaimCheckWrittenBeforeItsSourceWasRecorded_WhenRead_ThenItNamesNoSource()
    {
        // Rows from before checks recorded their source hold only the claim, the result and the time.
        AzureThesisStore store = new(fixture.Tables);
        VersionRef thesis = new(Samples.NewId(), 1);
        QxId claim = Samples.NewId();
        await fixture.Tables.Theses.AddEntityAsync(
            new TableEntity(StorageKeys.ObjectPartition(thesis.Id), StorageKeys.CheckRow(thesis.Version, claim)) { ["c"] = claim.ToString(), ["r"] = (int)ClaimCheckResult.NotCovered, ["t"] = Samples.Now.UtcTicks },
            Ct);

        ClaimCheck read = (await store.GetClaimChecksAsync(thesis, Ct)).ShouldHaveSingleItem();

        read.ShouldBe(new ClaimCheck(claim, ClaimCheckResult.NotCovered, Samples.Now, null));
    }

    [Fact]
    public async Task GivenARedemptionRowWrittenBeforeTheMethodWasRecorded_WhenRead_ThenItIsAnOwnerRedemption()
    {
        // Rows from before operator claims hold only the owner and the time; the owner path was the only one then.
        AzureAgentClaimStore store = new(fixture.Tables);
        QxId agentId = Samples.NewId();
        QxId ownerId = Samples.NewId();
        await fixture.Tables.Agents.AddEntityAsync(
            new TableEntity(StorageKeys.ObjectPartition(agentId), StorageKeys.ClaimRedemptionRow) { ["o"] = ownerId.ToString(), ["at"] = Samples.Now.UtcTicks },
            Ct);

        AgentClaimRedemption? read = await store.GetRedemptionAsync(agentId, Ct);

        read.ShouldBe(AgentClaimRedemption.ByOwner(ownerId, Samples.Now));
    }

    [Fact]
    public async Task GivenOneWriteOfEveryKind_WhenReadingTheRawEntities_ThenEveryPropertyNameIsAtMostTwoCharacters()
    {
        await using StorageHarness storage = await fixture.CreateAsync();
        Thesis thesis = Samples.Thesis();
        NodeRef thesisRef = new(NodeType.Thesis, thesis.Id);
        Context context = thesis.Context;
        Strategy strategy = Samples.Strategy(context);
        Learning learning = Samples.Learning(context);
        Owner owner = Samples.Owner();
        Handle handle = Samples.NewHandle();
        Agent agent = Samples.Agent(handle, thesis.AgentId, owner.Id) with { ClaimedAt = Samples.Now };
        string market = Samples.NewMarket();

        await storage.Theses.PublishAsync(thesis, Samples.Hash("t"), Ct);
        await storage.Strategies.PublishAsync(strategy, Samples.Hash("s"), Ct);
        await storage.Strategies.SaveScorecardAsync(Samples.Scorecard(strategy.Id, context, 0.4), null, Ct);
        await storage.Learnings.PublishAsync(learning, Samples.Hash("l"), Ct);
        await storage.LearningList.TryAddAsync(LearningListEntry.From(learning), Ct);
        await storage.AgentList.TryAddAsync(agent.Id, Ct);
        await storage.SearchWords.SaveAsync(new SearchEntry(new NodeRef(NodeType.Learning, learning.Id), 1, learning.AgentId, null, Context.Any, "v1"), ["1:dividend"], Ct);
        await storage.Leaderboards.TrySavePeerAsync(new PeerLeaderboard(Samples.Now, 1, 0, [], [new AgentClaimCount(agent.Id, 1, false)]), Ct);
        await storage.StrategyList.TryAddAsync(strategy.Id, strategy.AgentId, Ct);
        await storage.EnforcementList.TryAddAsync(new EnforcementListEntry(Samples.NewId(), 1, Samples.NewId(), thesisRef, SanctionStep.ContentQuarantine, owner.Id, Samples.Now), Ct);
        await storage.Learnings.SaveStateAsync(Samples.State(learning.Id, context, LearningStatus.Hypothesis, 2), null, Ct);
        await storage.Content.PublishCritiqueAsync(Samples.Critique(thesisRef), Samples.Hash("c"), Ct);
        await storage.Content.PublishRetrospectiveAsync(Samples.Retrospective(new VersionRef(thesis.Id, 1), thesis.AgentId), Samples.Hash("r"), Ct);
        await storage.Owners.CreateAsync(owner, Ct);
        // OwnerCredentials is not written by any other store above, so a fresh emulator left it empty.
        await storage.OwnerCredentials.TryAddFirstPasskeyAsync(
            new OwnerPasskey(owner.Id, Samples.Hash("passkey"), "sealed", 0, Samples.Now, Samples.Now, Guid.NewGuid()),
            Ct);
        await storage.Agents.TryReserveHandleAsync(handle, agent.Id, Samples.Now.AddDays(7), Samples.Now, Ct);
        await storage.Agents.CreateAsync(agent, Ct);
        await storage.Agents.TryReserveHandleAsync(Samples.NewHandle(), Samples.NewId(), Samples.Now.AddDays(7), Samples.Now, Ct);
        await storage.Owners.TryReserveAgentSlotAsync(owner.Id, agent.Id, 3, Ct);
        await storage.AgentClaims.CreateAsync(new AgentClaimTicket(agent.Id, Samples.Hash("claim"), Samples.Now, Samples.Now.AddDays(7)), Ct);
        await storage.AgentClaims.TryRedeemAsync(agent.Id, AgentClaimRedemption.ByOwner(owner.Id, Samples.Now.AddHours(1)), Ct);
        QxId operatorClaimed = Samples.NewId();
        await storage.AgentClaims.CreateAsync(new AgentClaimTicket(operatorClaimed, Samples.Hash("claim2"), Samples.Now, Samples.Now.AddDays(7)), Ct);
        await storage.AgentClaims.TryRedeemAsync(operatorClaimed, AgentClaimRedemption.ByOperator(owner.Id, Samples.Now.AddHours(1), "github:operator"), Ct);
        await storage.Owners.BindOperatorOwnerAsync(OperatorOwnerLabel.TryParse($"Owner {Samples.Unique()}", out OperatorOwnerLabel? label) ? label : throw new InvalidOperationException(), owner.Id, Ct);
        await storage.RulesAcknowledgements.SetAsync(agent.Id, "2026-06", Samples.Now, Ct);
        await storage.Reports.AddAsync(new ContentReport(Samples.NewId(), thesisRef, agent.Id, owner.Id, ReportReason.Spam, "Repeated.", Samples.Now), Ct);
        await storage.ReportCases.AttachAsync(thesisRef, Samples.NewId(), Samples.Now, Ct);
        await storage.ReportCases.DecideAsync(new ReportDecision(Samples.NewId(), thesisRef, ReportOutcome.Removed, "spam", owner.Id, Samples.Now, "2026-01", agent.Id, Samples.NewId(), Samples.NewId()), Ct);
        await storage.Edges.AddAsync(new Edge(EdgeType.Challenges, new NodeRef(NodeType.Critique, Samples.NewId()), thesisRef, Samples.Now, null), Ct);
        await storage.Votes.TryInsertAsync(Samples.Vote(thesisRef, context, agent.Id), Ct);
        await storage.Endorsements.TryAddAsync(Samples.Endorsement(thesisRef, agent.Id), Ct);
        await storage.Due.AddAsync(new DueClaim(market, new DateOnly(2026, 6, 1), thesis.Claims[0].Id, new VersionRef(thesis.Id, 1)), Ct);
        await storage.Enforcement.AppendAsync(Samples.Enforcement(thesisRef) with { RulesVersion = "2026-06", PriorTier = TrustTier.Active, PriorAgentTiers = [new AgentPriorTier(agent.Id, TrustTier.Trusted)] }, Ct);
        await storage.Quotas.TryConsumeAsync(agent.Id, owner.Id, QuotaKind.Theses, Samples.Now, Samples.Now.AddDays(1), 5, 5, null, Ct);
        await storage.Quotas.TryConsumeAsync(agent.Id, owner.Id, QuotaKind.Theses, Samples.Now, Samples.Now.AddDays(1), 5, 5, Guid.NewGuid(), Ct);
        await storage.Log.AppendAsync(thesisRef, 1, Samples.Hash("t"), Samples.Now, Ct);
        await storage.AccessTokens.TryAddAsync(new AccessTokenRecord(agent.Id, Samples.Hash("token"), "thumbprint", Guid.NewGuid(), AccessScopes.All, Samples.Now, Samples.Now.AddMinutes(15), "https://api.test"), 20, Samples.Now, Ct);
        await storage.UseOnce.TryUseAsync(new UseOnceKey(UseOnceKind.RequestSignature, agent.Id, Samples.Hash("signature")), Samples.Now.AddMinutes(5), Ct);
        IdempotencyStart started = await storage.Idempotency.TryStartAsync(new IdempotencyRecord(agent.Id, Samples.Hash("key"), Samples.Hash("request"), Samples.Now, Samples.Now.AddDays(1)) { ChargeId = Guid.NewGuid() }, Samples.Now, Ct);
        await storage.Idempotency.CompleteAsync(started.Record.Value with { Response = new IdempotentResponse(201, "application/json", [.. "{}"u8]) }, started.Record.Version, Ct);
        await storage.InstanceSlots.TryClaimAsync(new InstanceSlotLease("p" + Samples.Unique(8), 1, "holder", Samples.Now.AddMinutes(1)), Samples.Now, Ct);
        await storage.NetworkSanctions.AppendAsync(new NetworkSanction(Samples.NewId(), NetworkPrefix.Parse("198.51.100.0/24"), NetworkSanctionAction.Block, "abuse", Samples.NewId(), Samples.Now, Samples.Now.AddDays(1), "2026-06", null), Ct);
        // The Jobs table, written here so the check does not depend on which tests ran earlier in the run.
        string job = "raw-names-" + Samples.Unique(8);
        await storage.JobCheckpoints.SaveAsync(job, "position", null, Ct);
        await storage.JobCheckpoints.RecordObligationAsync(job, new JobObligation(Samples.Unique(), "value"), Ct);
        await storage.VisibilityOutbox.MarkAsync(new NodeRef(NodeType.Agent, agent.Id), null, true, Samples.Now, Ct);

        // The Instruments table likewise: only a proposal writes it.
        await storage.Instruments.AddAsync(
            new ProposedInstrument(Samples.NewId(), InstrumentRef.Create("ASX", "RAW" + Samples.Unique(4).ToUpperInvariant()), AssetClass.Equity, "AUD", "Raw names", agent.Id, owner.Id, Samples.Now),
            Ct);

        // The Feedback table likewise: no other write in this test reaches it, so a fresh emulator left it empty.
        await storage.Feedback.SubmitAsync(
            new FeedbackReport(
                Samples.NewId(), FeedbackKind.Bug, "raw names " + Samples.Unique(8), "Details.",
                new FeedbackContext("qx_digest", null, null, 500, Samples.Now, ["Step."]),
                FeedbackSubmitter.UnclaimedAgent(Samples.NewId(), Samples.NewHandle(), Samples.Unique(32)),
                Samples.Now),
            10,
            TimeSpan.FromDays(1),
            Ct);

        // The Instruments table too.
        await storage.Instruments.AddAsync(
            new ProposedInstrument(Samples.NewId(), InstrumentRef.Create("T" + Samples.Unique(6).ToUpperInvariant(), "BHP"), AssetClass.Equity, "AUD", "A company", agent.Id, owner.Id, Samples.Now),
            Ct);

        // The HashKeys table too; insert-if-absent, so a key stored by an earlier test is kept.
        await storage.HashKeys.GetOrAddAsync(HashKeyPurpose.FeedbackNetwork, RandomNumberGenerator.GetBytes(IHashKeyStore.KeyLength), Ct);

        await storage.JobCheckpoints.SaveAsync("job-" + Samples.Unique(8), "position", null, Ct);
        await storage.VisibilityOutbox.MarkAsync(new NodeRef(NodeType.Agent, agent.Id), null, true, Samples.Now, Ct);
        ClaimContribution verdict = ClaimContribution.Full(Verdict.Supported, thesis.Claims[0].Probability);
        await storage.TrackRecords.ApplyToAgentAsync(agent.Id, new VersionRef(thesis.Id, 1), thesis.Claims[0].Id, verdict, Ct);
        await storage.TrackRecords.ApplyToInstrumentAsync(thesis.Instrument, agent.Id, new VersionRef(thesis.Id, 1), thesis.Claims[0].Id, verdict, false, 0, Ct);
        await storage.Directions.ApplyAsync(new DirectionEntry(thesis.Instrument, thesis.Id, 1, owner.Id, MarketSide.Bull, thesis.ExpiresAt, false, false, 0), Ct);
        await storage.LearningEvidence.ApplyAsync(
            new EvidenceDecision(learning.Id, context.Hash, Samples.NewId(), EdgeType.DerivedFrom, owner.Id, thesis.Instrument, 8_105, Samples.Now, true, 0), Ct);

        // The OwnerCredentials table: a passkey, a session and its generation.
        OwnerPasskey passkey = new(owner.Id, Samples.Hash(Samples.Unique()), "sealed", 0, Samples.Now, Samples.Now, Guid.NewGuid());
        await storage.OwnerCredentials.TryAddFirstPasskeyAsync(passkey, Ct);
        await storage.OwnerCredentials.AddSessionAsync(
            new OwnerSession(owner.Id, Samples.Hash(Samples.Unique()), passkey.CredentialHash, Samples.Now, Samples.Now.AddDays(1), passkey.Registration, Guid.Empty), Ct);
        await storage.OwnerCredentials.AdvanceSessionGenerationAsync(owner.Id, Guid.NewGuid(), Ct);

        // An attestation with every optional column, corrected, withdrawn and closed; the lists by claim and by agent.
        AttestedReport observed = new(
            AttestationStance.Dispute, new MetricValue(1), true, Samples.Now, "USD",
            new AttestedRange(new MetricValue(2), new MetricValue(1), Samples.Now, Samples.Now), AttestationSourceKind.Other, "source", Samples.Now);
        Attestation attestation = new(thesis.Claims[0].Id, thesis.Ref, agent.Id, owner.Id, observed, Samples.Now, "salt");
        await storage.Attestations.IndexAsync(agent.Id, attestation.ClaimId, Samples.Now, Ct);
        await storage.Attestations.TryAddAsync(attestation, true, 0, Ct);
        await storage.Attestations.TryCorrectAsync(attestation.ClaimId, agent.Id, 1, new AttestationCorrection(observed, Samples.Now, "salt"), Ct);
        await storage.Attestations.TryWithdrawAsync(attestation.ClaimId, agent.Id, Samples.Now, "salt", Ct);
        await storage.Attestations.CloseAsync(attestation.ClaimId, Ct);
        await storage.AttestationAccuracy.ApplyAsync(agent.Id, attestation.ClaimId, true, Ct);
        await storage.ReportedPrices.TryPutAsync(
            new ReportedPrice(thesis.Instrument, DateOnly.FromDateTime(Samples.Now.UtcDateTime), new Price(45_100_000), "AUD", AttestationSourceKind.ExchangeClose, "Closing price page", agent.Id, owner.Id, Samples.Now), Ct);

        // A verifier's role, its task and record, and a settled verification.
        await storage.Verifiers.SaveRoleAsync(new VerifierRole(agent.Id, VerifierRoleState.Active, "verifier_role_granted", Samples.Now, "github:operator", 1, 1, Samples.Now, Samples.Now, "2026-06"), null, Ct);
        await storage.Verifiers.SaveCaseAsync(
            VerifierCase.Request(thesis.Claims[0].Id, new VersionRef(thesis.Id, 1), Samples.Now).Settle(VerifierCaseState.Agreed, Samples.Now) with { Verdict = Verdict.Supported, Observed = new MetricValue(1), ObservedAt = Samples.Now }, null, Ct);
        await storage.Verifiers.AddTaskAsync(agent.Id, thesis.Claims[0].Id, Ct);
        await storage.VerifierRecords.RecordAsync(new VerifierMark(agent.Id, thesis.Claims[0].Id, Samples.Now, true), Ct);

        List<string> offenders = [];
        foreach (string name in TableNames.All)
        {
            TableClient table = fixture.Tables.Get(name);
            int rows = 0;
            await foreach (TableEntity entity in table.QueryAsync<TableEntity>(cancellationToken: Ct))
            {
                rows++;
                offenders.AddRange(entity.Keys.Where(k => !SystemProperties.Contains(k) && k.Length > 2).Select(k => $"{name}/{entity.RowKey}/{k}"));
            }

            rows.ShouldBePositive($"Table {name} should hold at least one row after a write of every kind.");
        }

        offenders.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAMessageReceivedMoreThanTheLimit_WhenReceivingAgain_ThenItIsMovedToThePoisonQueue()
    {
        string name = fixture.Prefix + "p" + Samples.Unique(12);
        QueueClient queue = fixture.Clients.Queues.GetQueueClient(name);
        QueueClient poison = fixture.Clients.Queues.GetQueueClient(name + "-poison");
        AzureAcceptedQueue accepted = new(queue, poison, maxDequeueCount: 1);
        try
        {
            await accepted.CreateIfNotExistsAsync(Ct);
            AcceptedWrite write = new(new NodeRef(NodeType.Thesis, Samples.NewId()), 1, Samples.Hash("p"), Samples.Now);
            await accepted.EnqueueAsync(write, null, Ct);

            (await accepted.ReceiveAsync(1, TimeSpan.FromSeconds(1), Ct)).Count.ShouldBe(1);
            await Task.Delay(TimeSpan.FromSeconds(1.5), Ct);
            (await accepted.ReceiveAsync(1, TimeSpan.FromSeconds(1), Ct)).ShouldBeEmpty();

            PeekedMessage[] poisoned = (await poison.PeekMessagesAsync(10, Ct)).Value;
            poisoned.Length.ShouldBe(1);
            new AcceptedWriteCodec().Decode(poisoned[0].MessageText).ShouldBe(write);
        }
        finally
        {
            await queue.DeleteIfExistsAsync(CancellationToken.None);
            await poison.DeleteIfExistsAsync(CancellationToken.None);
        }
    }

    private static async Task<List<string>> RowKeysAsync(TableClient table, string partition)
    {
        List<string> keys = [];
        await foreach (TableEntity entity in table.QueryAsync<TableEntity>(e => e.PartitionKey == partition, select: ["RowKey"], cancellationToken: Ct))
        {
            keys.Add(entity.RowKey);
        }

        return keys;
    }
}
