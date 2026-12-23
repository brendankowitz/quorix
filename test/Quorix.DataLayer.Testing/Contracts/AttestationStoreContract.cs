// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>
/// <see cref="IAttestationStore"/> and <see cref="IAttestationAccuracyStore"/>: one report per agent, counts by owner that
/// follow every report, withdrawal and standing decision, whatever their order, and equal a recount.
/// </summary>
public abstract class AttestationStoreContract(IStorageFactory factory) : StorageContract(factory)
{
    private static readonly DateTimeOffset At = new(2026, 9, 30, 21, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task GivenAReport_WhenItIsStoredTwiceAndADifferentOneFollows_ThenTheFirstIsKeptAndCountsOnce()
    {
        // Arrange
        Attestation first = Report(Samples.NewId(), Samples.NewId(), Samples.NewId(), AttestationStance.Confirm);
        Attestation different = first with { Report = first.Report with { Stance = AttestationStance.Dispute, SourceRef = "another source" } };

        // Act
        AttestationWrite written = await Storage.Attestations.TryAddAsync(first, true, 1, Ct);
        AttestationWrite again = await Storage.Attestations.TryAddAsync(first, true, 1, Ct);
        AttestationWrite other = await Storage.Attestations.TryAddAsync(different, true, 2, Ct);

        // Assert
        (written, again, other).ShouldBe((AttestationWrite.Written, AttestationWrite.AlreadyExists, AttestationWrite.AlreadyExists));
        AttestationRecord stored = (await Storage.Attestations.GetAsync(first.ClaimId, first.AgentId, Ct)).ShouldNotBeNull();
        stored.First.ShouldBe(first);
        stored.Corrections.ShouldBeEmpty();
        stored.WithdrawnAt.ShouldBeNull();
        (await CountsAsync(first.ClaimId)).ShouldBe(new AttestationCounts(1, 0, 1, false));
    }

    [Fact]
    public async Task GivenReportsOfEachShape_WhenRead_ThenEveryFieldComesBack()
    {
        // Arrange
        QxId claim = Samples.NewId();
        Attestation touch = Report(claim, Samples.NewId(), Samples.NewId(), AttestationStance.Confirm);
        touch = touch with { Report = touch.Report with { Range = new AttestedRange(new MetricValue(130_000_000), new MetricValue(-5), At.AddDays(-9), At.AddTicks(7)), Unit = "USD" } };
        Attestation occurred = Report(claim, Samples.NewId(), Samples.NewId(), AttestationStance.Dispute);
        occurred = occurred with { Report = occurred.Report with { Value = null, Occurred = false, Unit = null, SourceKind = AttestationSourceKind.Filing } };

        // Act
        await Storage.Attestations.TryAddAsync(touch, true, 1, Ct);
        await Storage.Attestations.TryAddAsync(occurred, true, 1, Ct);

        // Assert
        (await Storage.Attestations.GetAsync(claim, touch.AgentId, Ct)).ShouldNotBeNull().First.ShouldBe(touch);
        (await Storage.Attestations.GetAsync(claim, occurred.AgentId, Ct)).ShouldNotBeNull().First.ShouldBe(occurred);
        (await Storage.Attestations.GetAsync(claim, Samples.NewId(), Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenAnOwnersAgentsAgreeThenDisagree_WhenCounted_ThenTheOwnerCountsOnceAndThenOnNeitherSide()
    {
        // Arrange
        (QxId claim, QxId owner) = (Samples.NewId(), Samples.NewId());
        Attestation dissenter = Report(claim, Samples.NewId(), owner, AttestationStance.Dispute);

        // Act
        await Storage.Attestations.TryAddAsync(Report(claim, Samples.NewId(), owner, AttestationStance.Confirm), true, 1, Ct);
        await Storage.Attestations.TryAddAsync(Report(claim, Samples.NewId(), owner, AttestationStance.Confirm), true, 1, Ct);
        await Storage.Attestations.TryAddAsync(Report(claim, Samples.NewId(), Samples.NewId(), AttestationStance.Dispute), true, 1, Ct);
        AttestationCounts agreed = await CountsAsync(claim);
        await Storage.Attestations.TryAddAsync(dissenter, true, 1, Ct);
        AttestationCounts disagreed = await CountsAsync(claim);
        await Storage.Attestations.TryWithdrawAsync(claim, dissenter.AgentId, At, "salt", Ct);

        // Assert
        agreed.ShouldBe(new AttestationCounts(1, 1, 3, false));
        disagreed.ShouldBe(new AttestationCounts(0, 1, 4, false));
        (await CountsAsync(claim)).ShouldBe(new AttestationCounts(1, 1, 4, false));
    }

    [Fact]
    public async Task GivenCorrectionsAndAWithdrawal_WhenStored_ThenTheyAreKeptAsHistoryAndOnlyTheWithdrawalChangesTheCount()
    {
        // Arrange
        Attestation first = Report(Samples.NewId(), Samples.NewId(), Samples.NewId(), AttestationStance.Confirm);
        AttestationCorrection one = new(first.Report with { Stance = AttestationStance.Dispute }, At.AddHours(1), "s1");
        AttestationCorrection two = new(first.Report with { SourceRef = "two" }, At.AddHours(2), "s2");
        await Storage.Attestations.TryAddAsync(first, true, 1, Ct);

        // Act
        AttestationWrite written = await Storage.Attestations.TryCorrectAsync(first.ClaimId, first.AgentId, 1, one, Ct);
        AttestationWrite repeated = await Storage.Attestations.TryCorrectAsync(first.ClaimId, first.AgentId, 1, two, Ct);
        await Storage.Attestations.TryCorrectAsync(first.ClaimId, first.AgentId, 2, two, Ct);
        AttestationCounts corrected = await CountsAsync(first.ClaimId);
        AttestationWrite withdrawn = await Storage.Attestations.TryWithdrawAsync(first.ClaimId, first.AgentId, At.AddHours(3), "s3", Ct);
        AttestationWrite again = await Storage.Attestations.TryWithdrawAsync(first.ClaimId, first.AgentId, At.AddHours(4), "s4", Ct);

        // Assert
        (written, repeated, withdrawn, again).ShouldBe((AttestationWrite.Written, AttestationWrite.AlreadyExists, AttestationWrite.Written, AttestationWrite.AlreadyExists));
        corrected.ShouldBe(new AttestationCounts(1, 0, 1, false));
        (await CountsAsync(first.ClaimId)).ShouldBe(new AttestationCounts(0, 0, 1, false));
        AttestationRecord stored = (await Storage.Attestations.GetAsync(first.ClaimId, first.AgentId, Ct)).ShouldNotBeNull();
        stored.First.ShouldBe(first);
        stored.Corrections.ShouldBe([one, two]);
        stored.Withdrawal.ShouldBe(new AttestationWithdrawal(At.AddHours(3), "s3"));
        (await Storage.Attestations.TryWithdrawAsync(first.ClaimId, Samples.NewId(), At, "s", Ct)).ShouldBe(AttestationWrite.NotFound);
    }

    [Fact]
    public async Task GivenAWithdrawnReport_WhenACorrectionArrives_ThenItIsRefusedAndNothingIsStored()
    {
        // Arrange
        Attestation first = Report(Samples.NewId(), Samples.NewId(), Samples.NewId(), AttestationStance.Confirm);
        AttestationCorrection one = new(first.Report with { SourceRef = "one" }, At.AddHours(1), "s1");
        await Storage.Attestations.TryAddAsync(first, true, 1, Ct);
        await Storage.Attestations.TryCorrectAsync(first.ClaimId, first.AgentId, 1, one, Ct);
        await Storage.Attestations.TryWithdrawAsync(first.ClaimId, first.AgentId, At.AddHours(2), "s2", Ct);

        // Act
        AttestationWrite late = await Storage.Attestations.TryCorrectAsync(first.ClaimId, first.AgentId, 2, one with { Salt = "s3" }, Ct);
        AttestationWrite repeated = await Storage.Attestations.TryCorrectAsync(first.ClaimId, first.AgentId, 1, one, Ct);

        // Assert: a correction stored before the withdrawal still answers as stored.
        (late, repeated).ShouldBe((AttestationWrite.Withdrawn, AttestationWrite.AlreadyExists));
        AttestationRecord stored = (await Storage.Attestations.GetAsync(first.ClaimId, first.AgentId, Ct)).ShouldNotBeNull();
        stored.Corrections.ShouldBe([one]);
        stored.WithdrawnAt.ShouldBe(At.AddHours(2));
        (await CountsAsync(first.ClaimId)).ShouldBe(new AttestationCounts(0, 0, 1, false));
    }

    [Fact]
    public async Task GivenACorrectionBeyondTheNextOneOrOfNoReport_WhenStored_ThenItIsRefusedAndTheNextOneStillFits()
    {
        // Arrange
        Attestation first = Report(Samples.NewId(), Samples.NewId(), Samples.NewId(), AttestationStance.Confirm);
        AttestationCorrection correction = new(first.Report with { SourceRef = "corrected" }, At.AddHours(1), "s1");
        AttestationWrite unreported = await Storage.Attestations.TryCorrectAsync(first.ClaimId, first.AgentId, 1, correction, Ct);
        AttestationRecord? orphan = await Storage.Attestations.GetAsync(first.ClaimId, first.AgentId, Ct);
        await Storage.Attestations.TryAddAsync(first, true, 1, Ct);

        // Act
        AttestationWrite second = await Storage.Attestations.TryCorrectAsync(first.ClaimId, first.AgentId, 2, correction, Ct);
        AttestationWrite third = await Storage.Attestations.TryCorrectAsync(first.ClaimId, first.AgentId, 3, correction, Ct);
        AttestationRecord unchanged = (await Storage.Attestations.GetAsync(first.ClaimId, first.AgentId, Ct)).ShouldNotBeNull();
        AttestationWrite next = await Storage.Attestations.TryCorrectAsync(first.ClaimId, first.AgentId, 1, correction, Ct);

        // Assert
        (unreported, second, third, next).ShouldBe((AttestationWrite.NotFound, AttestationWrite.NotFound, AttestationWrite.NotFound, AttestationWrite.Written));
        orphan.ShouldBeNull();
        unchanged.Corrections.ShouldBeEmpty();
        (await Storage.Attestations.GetAsync(first.ClaimId, first.AgentId, Ct)).ShouldNotBeNull().Corrections.ShouldBe([correction]);
        (await CountsAsync(first.ClaimId)).ShouldBe(new AttestationCounts(1, 0, 1, false));
    }

    [Fact]
    public async Task GivenACorrectionAndAWithdrawalAtTheSameMoment_WhenBothAreDone_ThenTheHistoryHoldsExactlyWhatWasWritten()
    {
        for (int i = 0; i < 20; i++)
        {
            // Arrange
            Attestation first = Report(Samples.NewId(), Samples.NewId(), Samples.NewId(), AttestationStance.Confirm);
            await Storage.Attestations.TryAddAsync(first, true, 1, Ct);

            // Act
            Task<AttestationWrite> correcting = Task.Run(() => Storage.Attestations.TryCorrectAsync(first.ClaimId, first.AgentId, 1, new AttestationCorrection(first.Report, At.AddHours(1), "s1"), Ct), Ct);
            Task<AttestationWrite> withdrawing = Task.Run(() => Storage.Attestations.TryWithdrawAsync(first.ClaimId, first.AgentId, At.AddHours(1), "s2", Ct), Ct);
            AttestationWrite corrected = await correcting;

            // Assert
            (await withdrawing).ShouldBe(AttestationWrite.Written);
            corrected.ShouldBeOneOf(AttestationWrite.Written, AttestationWrite.Withdrawn);
            AttestationRecord stored = (await Storage.Attestations.GetAsync(first.ClaimId, first.AgentId, Ct)).ShouldNotBeNull();
            stored.Corrections.Length.ShouldBe(corrected == AttestationWrite.Written ? 1 : 0);
            (await CountsAsync(first.ClaimId)).ShouldBe(new AttestationCounts(0, 0, 1, false));
        }
    }

    [Fact]
    public async Task GivenStandingDecisionsOutOfOrder_WhenApplied_ThenTheNewestGenerationDecidesAndAWithdrawalStays()
    {
        // Arrange
        Attestation report = Report(Samples.NewId(), Samples.NewId(), Samples.NewId(), AttestationStance.Confirm);
        await Storage.Attestations.TryAddAsync(report, true, 1, Ct);

        // Act: a ban, a late replay of the old decision, the ban again, the overturn.
        await DecideAsync(report, false, 2);
        AttestationCounts banned = await CountsAsync(report.ClaimId);
        AttesterState? stale = await DecideAsync(report, true, 1);
        await DecideAsync(report, false, 2);
        AttestationCounts stillBanned = await CountsAsync(report.ClaimId);
        await DecideAsync(report, true, 3);
        AttestationCounts restored = await CountsAsync(report.ClaimId);
        await Storage.Attestations.TryWithdrawAsync(report.ClaimId, report.AgentId, At, "s", Ct);
        await DecideAsync(report, true, 4);

        // Assert
        banned.ShouldBe(new AttestationCounts(0, 0, 1, false));
        stale.ShouldBe(new AttesterState(report.OwnerId, AttestationStance.Confirm, false, 2, false));
        stillBanned.ShouldBe(banned);
        restored.ShouldBe(new AttestationCounts(1, 0, 1, false));
        (await CountsAsync(report.ClaimId)).ShouldBe(banned);
    }

    [Fact]
    public async Task GivenABanWalkedBeforeTheReportLands_WhenItComesWithTheOlderDecision_ThenItIsRefusedUntilTheStandingIsReadAgain()
    {
        // Arrange
        Attestation report = Report(Samples.NewId(), Samples.NewId(), Samples.NewId(), AttestationStance.Confirm);

        // Act
        await DecideAsync(report, false, 2);
        AttestationWrite older = await Storage.Attestations.TryAddAsync(report, true, 1, Ct);
        AttestationRecord? refused = await Storage.Attestations.GetAsync(report.ClaimId, report.AgentId, Ct);
        AttestationWrite read = await Storage.Attestations.TryAddAsync(report, false, 2, Ct);

        // Assert
        (older, refused, read).ShouldBe((AttestationWrite.Outdated, null, AttestationWrite.Written));
        (await CountsAsync(report.ClaimId)).ShouldBe(new AttestationCounts(0, 0, 1, false));
    }

    [Fact]
    public async Task GivenADecisionForTheAgentsNewOwnerBeforeTheReport_WhenAReportOfItsBannedOwnerLands_ThenItNeverCounts()
    {
        // Arrange: the agent moved to an owner in good standing, and a walk decided so before the report landed.
        Attestation report = Report(Samples.NewId(), Samples.NewId(), Samples.NewId(), AttestationStance.Confirm);
        await DecideAsync(report, true, 6);

        // Act: the report is filed under the owner before, who is banned; its own history makes the generation read again larger.
        AttestationWrite older = await Storage.Attestations.TryAddAsync(report, false, 5, Ct);
        AttestationWrite read = await Storage.Attestations.TryAddAsync(report, false, 10, Ct);

        // Assert
        (older, read).ShouldBe((AttestationWrite.Outdated, AttestationWrite.Written));
        (await CountsAsync(report.ClaimId)).ShouldBe(new AttestationCounts(0, 0, 1, false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenADecisionBeforeTheReport_WhenItComesWithTheOppositeOneOfTheSameGeneration_ThenItIsRefusedAndTheSameOneIsStored(bool decided)
    {
        // Arrange: the walk decided for one owner of the agent, the report is filed under another, and their histories are as long.
        Attestation report = Report(Samples.NewId(), Samples.NewId(), Samples.NewId(), AttestationStance.Confirm);
        await DecideAsync(report, decided, 4);

        // Act
        AttestationWrite opposite = await Storage.Attestations.TryAddAsync(report, !decided, 4, Ct);
        AttestationRecord? refused = await Storage.Attestations.GetAsync(report.ClaimId, report.AgentId, Ct);
        AttestationWrite same = await Storage.Attestations.TryAddAsync(report, decided, 4, Ct);

        // Assert
        (opposite, refused, same).ShouldBe((AttestationWrite.Outdated, null, AttestationWrite.Written));
        (await CountsAsync(report.ClaimId)).ShouldBe(new AttestationCounts(decided ? 1 : 0, 0, 1, false));
    }

    [Fact]
    public async Task GivenAnOfficialResult_WhenTheClaimIsClosed_ThenItSaysWhetherReportsExistAndTakesNoMore()
    {
        // Arrange
        Attestation report = Report(Samples.NewId(), Samples.NewId(), Samples.NewId(), AttestationStance.Confirm);
        QxId unattested = Samples.NewId();
        await Storage.Attestations.TryAddAsync(report, true, 1, Ct);

        // Act
        bool any = await Storage.Attestations.CloseAsync(report.ClaimId, Ct);
        bool again = await Storage.Attestations.CloseAsync(report.ClaimId, Ct);
        bool none = await Storage.Attestations.CloseAsync(unattested, Ct);

        // Assert: a repeat of the stored report still answers as one; withdrawing stays possible.
        (any, again, none).ShouldBe((true, true, false));
        (await Storage.Attestations.TryAddAsync(report, true, 1, Ct)).ShouldBe(AttestationWrite.AlreadyExists);
        (await Storage.Attestations.TryAddAsync(Report(report.ClaimId, Samples.NewId(), Samples.NewId(), AttestationStance.Confirm), true, 1, Ct)).ShouldBe(AttestationWrite.Closed);
        (await CountsAsync(report.ClaimId)).ShouldBe(new AttestationCounts(1, 0, 1, true));
        (await CountsAsync(unattested)).ShouldBe(new AttestationCounts(0, 0, 0, true));
        (await Storage.Attestations.TryWithdrawAsync(report.ClaimId, report.AgentId, At, "s", Ct)).ShouldBe(AttestationWrite.Written);
    }

    [Fact]
    public async Task GivenManyHistories_WhenPaged_ThenEachAgentComesOnceWithItsWholeHistory()
    {
        // Arrange
        QxId claim = Samples.NewId();
        List<QxId> agents = [];
        for (int i = 0; i < 7; i++)
        {
            Attestation report = Report(claim, Samples.NewId(), Samples.NewId(), AttestationStance.Confirm);
            agents.Add(report.AgentId);
            await Storage.Attestations.TryAddAsync(report, true, 1, Ct);
            for (int c = 1; c <= AttestationRecord.MaxCorrections; c++)
            {
                await Storage.Attestations.TryCorrectAsync(claim, report.AgentId, c, new AttestationCorrection(report.Report, At.AddHours(c), $"s{c}"), Ct);
            }

            await Storage.Attestations.TryWithdrawAsync(claim, report.AgentId, At.AddDays(1), "s", Ct);
        }

        // Act
        List<AttestationRecord> read = [];
        string? token = null;
        for (int i = 0; i < 3; i++)
        {
            Page<StoredAttestation> page = await Storage.Attestations.ListAsync(claim, 3, token, Ct);
            page.Items.Count.ShouldBeLessThanOrEqualTo(3);
            read.AddRange(page.Items.Select(a => a.Record.ShouldNotBeNull(a.Error)));
            page.Items.ShouldAllBe(a => a.Agent == a.Record!.First.AgentId.ToString());
            token = page.ContinuationToken;
            if (token is null)
            {
                break;
            }
        }

        // Assert
        token.ShouldBeNull("three pages hold the seven histories");
        read.Select(r => r.First.AgentId).ShouldBe(agents.Order());
        read.ShouldAllBe(r => r.Corrections.Length == AttestationRecord.MaxCorrections && r.WithdrawnAt != null);
    }

    [Fact]
    public async Task GivenClaimsIndexed_WhenListingByAgent_ThenTheyComeNewestFirstPageByPage()
    {
        // Arrange
        (QxId agent, QxId older, QxId newer) = (Samples.NewId(), Samples.NewId(), Samples.NewId());
        await Storage.Attestations.IndexAsync(agent, older, At, Ct);
        await Storage.Attestations.IndexAsync(agent, newer, At.AddSeconds(1), Ct);
        await Storage.Attestations.IndexAsync(agent, newer, At.AddSeconds(1), Ct);

        // Act
        Page<QxId> first = await Storage.Attestations.ListByAgentAsync(agent, 1, null, Ct);
        Page<QxId> second = await Storage.Attestations.ListByAgentAsync(agent, 5, first.ContinuationToken.ShouldNotBeNull(), Ct);

        // Assert
        first.Items.ShouldBe([newer]);
        second.Items.ShouldBe([older]);
        second.ContinuationToken.ShouldBeNull();
    }

    [Fact]
    public async Task GivenConcurrentReportsWithdrawalsAndDecisions_WhenAllAreDone_ThenTheCountsEqualTheHistories()
    {
        // Arrange: 24 agents of 8 owners; owner 0's agents disagree, every fourth agent withdraws, agent 5 is banned.
        QxId claim = Samples.NewId();
        QxId[] owners = [.. Enumerable.Range(0, 8).Select(_ => Samples.NewId())];
        Attestation[] reports =
        [
            .. Enumerable.Range(0, 24).Select(i => Report(claim, Samples.NewId(), owners[i % 8], i == 8 || i % 8 == 3 ? AttestationStance.Dispute : AttestationStance.Confirm)),
        ];

        // Act
        await Task.WhenAll(reports.Select(async (r, i) =>
        {
            await UntilAsync(async () => await Storage.Attestations.TryAddAsync(r, true, 1, Ct) != AttestationWrite.Contended);
            if (i % 4 == 0 && i != 8 && i != 0)
            {
                await UntilAsync(async () => await Storage.Attestations.TryWithdrawAsync(claim, r.AgentId, At, "s", Ct) != AttestationWrite.Contended);
            }

            if (i == 5)
            {
                await UntilAsync(async () => await DecideAsync(r, false, 2) is not null);
            }
        }));

        // Assert: owner 0 disagrees (0 confirms, 8 disputes); owner 4's three agents withdrew; owner 3 disputes; the rest confirm.
        AttestationCounts counts = await CountsAsync(claim);
        counts.ShouldBe(new AttestationCounts(5, 1, 24, false));
        (await Storage.Attestations.RecountAsync(claim, (_, _, _) => throw new InvalidOperationException("No decision was lost."), Ct)).ShouldBeTrue();
        (await CountsAsync(claim)).ShouldBe(counts);
    }

    [Fact]
    public async Task GivenARecountThatIsNotFinished_WhenTheClaimIsWritten_ThenEveryChangeIsRefusedAndOnlyRepeatsAndAClosureAreAnswered()
    {
        // Arrange: four agents, one of which withdrew, and one step of a recount.
        QxId claim = Samples.NewId();
        Attestation[] reports = [.. Enumerable.Range(0, 4).Select(_ => Report(claim, Samples.NewId(), Samples.NewId(), AttestationStance.Confirm))];
        foreach (Attestation report in reports)
        {
            (await Storage.Attestations.TryAddAsync(report, true, 1, Ct)).ShouldBe(AttestationWrite.Written);
        }

        (Attestation first, Attestation withdrawn) = (reports[0], reports[1]);
        Attestation late = Report(claim, Samples.NewId(), Samples.NewId(), AttestationStance.Dispute);
        AttestationCorrection correction = new(first.Report, At, "s");
        (await Storage.Attestations.TryCorrectAsync(claim, first.AgentId, 1, correction, Ct)).ShouldBe(AttestationWrite.Written);
        (await Storage.Attestations.TryWithdrawAsync(claim, withdrawn.AgentId, At, "s", Ct)).ShouldBe(AttestationWrite.Written);
        AttestationCounts before = await CountsAsync(claim);
        AttestationRecount? step = await Storage.Attestations.RecountAsync(claim, 1, NeverLost, Ct);

        // Act and assert: every change is refused, an unchanged decision too, as the state it repeats is not sure yet.
        step.ShouldNotBeNull().Reports.ShouldBeNull();
        await RefusedAsync(() => Storage.Attestations.TryAddAsync(late, true, 1, Ct));
        await RefusedAsync(() => Storage.Attestations.TryCorrectAsync(claim, first.AgentId, 2, correction, Ct));
        await RefusedAsync(() => Storage.Attestations.TryWithdrawAsync(claim, first.AgentId, At, "s", Ct));
        await RefusedAsync(() => DecideAsync(first, false, 2));
        await RefusedAsync(() => DecideAsync(first, true, 1));
        await RefusedAsync(() => DecideAsync(late, true, 1));

        // What needs no change is answered.
        (await Storage.Attestations.TryAddAsync(first, true, 1, Ct)).ShouldBe(AttestationWrite.AlreadyExists);
        (await Storage.Attestations.TryCorrectAsync(claim, first.AgentId, 1, correction, Ct)).ShouldBe(AttestationWrite.AlreadyExists);
        (await Storage.Attestations.TryCorrectAsync(claim, late.AgentId, 1, correction, Ct)).ShouldBe(AttestationWrite.NotFound);
        (await Storage.Attestations.TryWithdrawAsync(claim, withdrawn.AgentId, At, "s", Ct)).ShouldBe(AttestationWrite.AlreadyExists);
        (await Storage.Attestations.TryWithdrawAsync(claim, late.AgentId, At, "s", Ct)).ShouldBe(AttestationWrite.NotFound);
        (await CountsAsync(claim)).ShouldBe(before);

        // A closure is stored, and then what a closed claim refuses is answered as ever.
        (await Storage.Attestations.CloseAsync(claim, Ct)).ShouldBeTrue();
        (await Storage.Attestations.TryAddAsync(late, true, 1, Ct)).ShouldBe(AttestationWrite.Closed);
        (await CountsAsync(claim)).ShouldBe(before with { Closed = true });

        // Once the recount is finished, changes are taken again.
        (await Storage.Attestations.RecountAsync(claim, NeverLost, Ct, limit: 1)).ShouldBeTrue();
        (await CountsAsync(claim)).ShouldBe(before with { Closed = true });
        (await Storage.Attestations.TryWithdrawAsync(claim, first.AgentId, At, "s", Ct)).ShouldBe(AttestationWrite.Written);
        (await DecideAsync(reports[2], false, 2)).ShouldNotBeNull();
        (await CountsAsync(claim)).ShouldBe(new AttestationCounts(1, 0, 4, true));

        static Task<(bool Counted, long Generation)> NeverLost(QxId agent, QxId? owner, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("No decision was lost.");

        static async Task RefusedAsync(Func<Task> change) => await Should.ThrowAsync<DamagedAttestationsException>(change);
    }

    [Fact]
    public async Task GivenAScoreDeliveredTwiceAndOverridden_WhenApplied_ThenTheTotalCountsTheClaimOnce()
    {
        // Arrange
        (QxId agent, QxId claim) = (Samples.NewId(), Samples.NewId());

        // Act
        AggregateWrite first = await Storage.AttestationAccuracy.ApplyAsync(agent, claim, true, Ct);
        AggregateWrite again = await Storage.AttestationAccuracy.ApplyAsync(agent, claim, true, Ct);
        await Storage.AttestationAccuracy.ApplyAsync(agent, Samples.NewId(), true, Ct);
        AttestationAccuracy before = await Storage.AttestationAccuracy.GetAsync(agent, Ct);
        await Storage.AttestationAccuracy.ApplyAsync(agent, claim, false, Ct);

        // Assert
        (first, again).ShouldBe((AggregateWrite.Applied, AggregateWrite.Unchanged));
        before.ShouldBe(new AttestationAccuracy(2, 2));
        before.BasisPoints.ShouldBe(10_000);
        AttestationAccuracy after = await Storage.AttestationAccuracy.GetAsync(agent, Ct);
        after.ShouldBe(new AttestationAccuracy(2, 1));
        after.BasisPoints.ShouldBe(7_500);
        (await Storage.AttestationAccuracy.GetAsync(Samples.NewId(), Ct)).ShouldBe(AttestationAccuracy.None);
    }

    [Fact]
    public async Task GivenManyClaimsOfOneAgentScoredAtOnce_WhenAllAreApplied_ThenTheTotalHoldsEveryScore()
    {
        // Arrange: enough to collide on the agent's one total, few enough for every writer to land within its attempts.
        QxId agent = Samples.NewId();
        (QxId Claim, bool Right)[] scores = [.. Enumerable.Range(0, 6).Select(i => (Samples.NewId(), i % 3 != 0))];

        // Act
        await Task.WhenAll(scores.Select(s => Task.Run(() => Storage.AttestationAccuracy.ApplyAsync(agent, s.Claim, s.Right, Ct), Ct)));

        // Assert
        (await Storage.AttestationAccuracy.GetAsync(agent, Ct)).ShouldBe(new AttestationAccuracy(6, 4));
    }

    private static Attestation Report(QxId claim, QxId agent, QxId owner, AttestationStance stance) => new(
        claim,
        new VersionRef(Samples.NewId(), 1),
        agent,
        owner,
        new AttestedReport(stance, new MetricValue(120_500_000), null, At.AddHours(-1), "USD", null, AttestationSourceKind.ExchangeClose, "official close", At.AddMinutes(-5)),
        At,
        "salt");

    private static async Task UntilAsync(Func<Task<bool>> attempt)
    {
        for (int i = 0; i < 100; i++)
        {
            if (await attempt())
            {
                return;
            }
        }

        throw new InvalidOperationException("The write was still contended after 100 tries.");
    }

    private Task<AttestationCounts> CountsAsync(QxId claim) => Storage.Attestations.GetCountsAsync(claim, Ct);

    private Task<AttesterState?> DecideAsync(Attestation report, bool counted, long generation) =>
        Storage.Attestations.DecideAsync(report.ClaimId, report.AgentId, counted, generation, Ct);
}
