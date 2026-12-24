// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>
/// The contract of <see cref="IVerifierStore"/> and <see cref="IVerifierRecordStore"/>: roles and cases read back whole
/// and change only with the token read, and marks are recorded once however often they are repeated.
/// </summary>
public abstract class VerifierStoreContract(IStorageFactory factory) : StorageContract(factory)
{
    private static readonly DateTimeOffset At = Samples.Now;

    [Fact]
    public async Task GivenARole_WhenSavedWithAndWithoutTheTokenRead_ThenOnlyTheCurrentTokenReplacesIt()
    {
        // Arrange
        VerifierRole granted = Role(Samples.NewId());

        // Act
        ConditionalWriteResult first = await Storage.Verifiers.SaveRoleAsync(granted, null, Ct);
        ConditionalWriteResult again = await Storage.Verifiers.SaveRoleAsync(granted, null, Ct);
        VerifierRole paused = granted with { State = VerifierRoleState.Paused, ChangedBy = null, Sequence = 2, ChangedAt = At.AddDays(1), ReasonCode = "verifier_role_paused_no_shows" };
        ConditionalWriteResult replaced = await Storage.Verifiers.SaveRoleAsync(paused, first.Version, Ct);
        ConditionalWriteResult stale = await Storage.Verifiers.SaveRoleAsync(granted, first.Version, Ct);

        // Assert
        (first.Status, again.Status, replaced.Status, stale.Status).ShouldBe(
            (ConditionalWriteStatus.Updated, ConditionalWriteStatus.PreconditionFailed, ConditionalWriteStatus.Updated, ConditionalWriteStatus.PreconditionFailed));
        (await Storage.Verifiers.GetRoleAsync(granted.AgentId, Ct)).ShouldNotBeNull().Value.ShouldBe(paused);
        (await Storage.Verifiers.GetRoleAsync(Samples.NewId(), Ct)).ShouldBeNull();
        (await Storage.Verifiers.SaveRoleAsync(Role(Samples.NewId()), first.Version, Ct)).Status.ShouldBe(ConditionalWriteStatus.NotFound);
    }

    [Fact]
    public async Task GivenSeveralRoles_WhenListedAPageAtATime_ThenEachIsListedOnceWithATokenThatSavesIt()
    {
        // Arrange
        VerifierRole[] roles = [.. Enumerable.Range(0, 3).Select(_ => Role(Samples.NewId()))];
        foreach (VerifierRole role in roles)
        {
            await Storage.Verifiers.SaveRoleAsync(role, null, Ct);
        }

        // Act
        List<QxId> listed = [];
        string? token = null;
        do
        {
            Page<QxId> page = await Storage.Verifiers.ListRolesAsync(1, token, Ct);
            listed.AddRange(page.Items);
            token = page.ContinuationToken;
        }
        while (token is not null);

        // Assert
        listed.Where(a => roles.Any(r => r.AgentId == a)).ShouldBe(roles.Select(r => r.AgentId).Order());
        Versioned<VerifierRole> one = (await Storage.Verifiers.GetRoleAsync(roles[0].AgentId, Ct))!;
        one.Value.ShouldBe(roles[0]);
        (await Storage.Verifiers.SaveRoleAsync(one.Value with { Sequence = 2 }, one.Version, Ct)).Status.ShouldBe(ConditionalWriteStatus.Updated);
    }

    [Fact]
    public async Task GivenACaseWithReportsOfEveryShape_WhenRead_ThenEveryFieldComesBack()
    {
        // Arrange
        VerifierCase stored = VerifierCase.Request(Samples.NewId(), new VersionRef(Samples.NewId(), 3), At) with
        {
            State = VerifierCaseState.Agreed,
            SettledAt = At.AddDays(4),
            Verdict = Verdict.Rejected,
            Observed = new MetricValue(-7),
            ObservedAt = At.AddTicks(3),
            NextAssignAt = At.AddHours(23),
            Tasks =
            [
                Task(1, VerifierTaskState.Missed, null),
                Task(1, VerifierTaskState.Reported, new AttestedReport(
                    AttestationStance.Confirm, new MetricValue(130_000_001), null, At, "USD",
                    new AttestedRange(new MetricValue(5), new MetricValue(-5), At.AddDays(-3), At.AddTicks(1)),
                    AttestationSourceKind.ExchangeClose, "\"quoted\" \\ caf\u00e9 \u65e5\u672c", At.AddHours(1))),
                Task(2, VerifierTaskState.Cancelled, new AttestedReport(AttestationStance.Dispute, null, false, At, null, null, AttestationSourceKind.Filing, "8-K", At)),
                Task(2, VerifierTaskState.Open, null),
            ],
        };

        // Act
        ConditionalWriteResult saved = await Storage.Verifiers.SaveCaseAsync(stored, null, Ct);

        // Assert
        Versioned<VerifierCase> read = (await Storage.Verifiers.GetCaseAsync(stored.ClaimId, Ct)).ShouldNotBeNull();
        read.Version.ShouldBe(saved.Version!.Value);
        read.Value.Tasks.ShouldBe(stored.Tasks);
        (read.Value with { Tasks = stored.Tasks }).ShouldBe(stored);
        (await Storage.Verifiers.GetCaseAsync(Samples.NewId(), Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenTheLargestCase_WhenSaved_ThenItFits()
    {
        // Arrange: every task with the longest reference, in characters that take the most room.
        AttestedReport longest = new(
            AttestationStance.Confirm, new MetricValue(long.MinValue), null, At, "USD", new AttestedRange(new MetricValue(long.MaxValue), new MetricValue(long.MinValue), At, At),
            AttestationSourceKind.Other, string.Concat(Enumerable.Repeat("\U0001F600", AttestedReport.SourceRefMaxLength)), At);
        VerifierCase full = VerifierCase.Request(Samples.NewId(), new VersionRef(Samples.NewId(), 1), At) with
        {
            Tasks = [.. Enumerable.Range(0, VerifierCase.MaxTasks).Select(i => Task((i % 2) + 1, VerifierTaskState.Cancelled, longest))],
        };

        // Act
        await Storage.Verifiers.SaveCaseAsync(full, null, Ct);

        // Assert
        (await Storage.Verifiers.GetCaseAsync(full.ClaimId, Ct)).ShouldNotBeNull().Value.Tasks.ShouldBe(full.Tasks);
    }

    [Theory]
    [InlineData(VerifierTaskState.Reported, false, true, true)]
    [InlineData(VerifierTaskState.Reported, true, false, true)]
    [InlineData(VerifierTaskState.Reported, true, true, false)]
    [InlineData(VerifierTaskState.Reported, false, false, false)]
    [InlineData(VerifierTaskState.Cancelled, true, false, true)]
    [InlineData(VerifierTaskState.Cancelled, true, true, false)]
    [InlineData(VerifierTaskState.Open, true, true, true)]
    [InlineData(VerifierTaskState.Missed, true, true, true)]
    public async Task GivenATaskThatDoesNotAgreeWithItsReport_WhenSaved_ThenItIsRefusedAndNothingIsStored(VerifierTaskState state, bool report, bool time, bool salt)
    {
        // Arrange
        VerifierTask whole = Task(1, state, new AttestedReport(AttestationStance.Dispute, null, false, At, null, null, AttestationSourceKind.Filing, "8-K", At));
        VerifierCase stored = VerifierCase.Request(Samples.NewId(), new VersionRef(Samples.NewId(), 1), At) with
        {
            Tasks = [whole with { Report = report ? whole.Report : null, ReportedAt = time ? whole.ReportedAt : null, Salt = salt ? whole.Salt : null }],
        };

        // Act and assert
        await Should.ThrowAsync<ArgumentException>(async () => await Storage.Verifiers.SaveCaseAsync(stored, null, Ct));
        (await Storage.Verifiers.GetCaseAsync(stored.ClaimId, Ct)).ShouldBeNull();
    }

    [Theory]
    [InlineData(99, false, (int)AttestationSourceKind.Filing, "8-K", null)]
    [InlineData((int)AttestationStance.Dispute, false, 99, "8-K", null)]
    [InlineData((int)AttestationStance.Dispute, false, (int)AttestationSourceKind.Filing, null, null)]
    [InlineData((int)AttestationStance.Dispute, null, (int)AttestationSourceKind.Filing, "8-K", null)]
    [InlineData((int)AttestationStance.Dispute, false, (int)AttestationSourceKind.Filing, "8-K", 5L)]
    public async Task GivenAReportThatContradictsItself_WhenSaved_ThenItIsRefusedAndNothingIsStored(int stance, bool? occurred, int kind, string? source, long? value)
    {
        // Arrange
        AttestedReport report = new((AttestationStance)stance, value is { } micros ? new MetricValue(micros) : null, occurred, At, null, null, (AttestationSourceKind)kind, source!, At);
        VerifierCase stored = VerifierCase.Request(Samples.NewId(), new VersionRef(Samples.NewId(), 1), At) with { Tasks = [Task(1, VerifierTaskState.Reported, report)] };

        // Act and assert
        await Should.ThrowAsync<ArgumentException>(async () => await Storage.Verifiers.SaveCaseAsync(stored, null, Ct));
        (await Storage.Verifiers.GetCaseAsync(stored.ClaimId, Ct)).ShouldBeNull();
    }

    [Theory]
    [InlineData(0, 1, (int)VerifierTaskState.Open, null)]
    [InlineData(99, 1, (int)VerifierTaskState.Open, null)]
    [InlineData(1, 0, (int)VerifierTaskState.Open, null)]
    [InlineData(1, 3, (int)VerifierTaskState.Open, null)]
    [InlineData(1, 1, 99, null)]
    [InlineData(2, 1, (int)VerifierTaskState.Cancelled, null)]
    [InlineData(2, 1, (int)VerifierTaskState.Cancelled, (int)Verdict.Pending)]
    [InlineData(2, 1, (int)VerifierTaskState.Cancelled, 99)]
    public async Task GivenACaseThatContradictsItself_WhenSaved_ThenItIsRefusedAndNothingIsStored(int state, int slot, int task, int? verdict)
    {
        // Arrange
        VerifierCase stored = VerifierCase.Request(Samples.NewId(), new VersionRef(Samples.NewId(), 1), At) with
        {
            State = (VerifierCaseState)state,
            Verdict = (Verdict?)verdict,
            Tasks = [Task(slot, (VerifierTaskState)task, null)],
        };

        // Act and assert
        await Should.ThrowAsync<ArgumentException>(async () => await Storage.Verifiers.SaveCaseAsync(stored, null, Ct));
        (await Storage.Verifiers.GetCaseAsync(stored.ClaimId, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenTwoWorkersReadACase_WhenBothSave_ThenOneLosesAndNothingIsMerged()
    {
        // Arrange
        VerifierCase opened = VerifierCase.Request(Samples.NewId(), new VersionRef(Samples.NewId(), 1), At);
        VersionToken read = (await Storage.Verifiers.SaveCaseAsync(opened, null, Ct)).Version!.Value;

        // Act
        ConditionalWriteResult[] writes = await System.Threading.Tasks.Task.WhenAll(
            Storage.Verifiers.SaveCaseAsync(opened with { Tasks = [Task(1, VerifierTaskState.Open, null)] }, read, Ct),
            Storage.Verifiers.SaveCaseAsync(opened with { Tasks = [Task(2, VerifierTaskState.Open, null)] }, read, Ct));

        // Assert
        writes.Count(w => w.Status == ConditionalWriteStatus.Updated).ShouldBe(1);
        writes.Count(w => w.Status == ConditionalWriteStatus.PreconditionFailed).ShouldBe(1);
        (await Storage.Verifiers.GetCaseAsync(opened.ClaimId, Ct)).ShouldNotBeNull().Value.Tasks.Length.ShouldBe(1);
    }

    [Fact]
    public async Task GivenClaimsListedUnderAnAgent_WhenPagedAndRemoved_ThenOnlyItsOwnRemain()
    {
        // Arrange
        (QxId agent, QxId other) = (Samples.NewId(), Samples.NewId());
        QxId[] claims = [Samples.NewId(), Samples.NewId(), Samples.NewId()];
        foreach (QxId claim in claims)
        {
            await Storage.Verifiers.AddTaskAsync(agent, claim, Ct);
        }

        await Storage.Verifiers.AddTaskAsync(agent, claims[0], Ct);
        await Storage.Verifiers.AddTaskAsync(other, claims[0], Ct);

        // Act
        await Storage.Verifiers.RemoveTaskAsync(agent, claims[1], Ct);
        await Storage.Verifiers.RemoveTaskAsync(agent, claims[1], Ct);
        List<QxId> listed = [];
        string? token = null;
        do
        {
            Page<QxId> page = await Storage.Verifiers.ListTasksAsync(agent, 1, token, Ct);
            listed.AddRange(page.Items);
            token = page.ContinuationToken;
        }
        while (token is not null);

        // Assert
        listed.ShouldBe([claims[0], claims[2]]);
    }

    [Fact]
    public async Task GivenMarksRecordedTwice_WhenListed_ThenEachIsOnceNewestFirstAndTheKindsAreApart()
    {
        // Arrange
        (QxId agent, QxId claim) = (Samples.NewId(), Samples.NewId());
        VerifierMark old = new(agent, claim, At, true);
        VerifierMark recent = new(agent, Samples.NewId(), At.AddDays(2), false);
        VerifierMark missed = new(agent, claim, At.AddDays(1), null);

        // Act
        foreach (VerifierMark mark in new[] { old, recent, missed, old, missed, new VerifierMark(Samples.NewId(), claim, At, true) })
        {
            await Storage.VerifierRecords.RecordAsync(mark, Ct);
        }

        // Assert
        (await Storage.VerifierRecords.ListScoredAsync(agent, 10, Ct)).ShouldBe([recent, old]);
        (await Storage.VerifierRecords.ListScoredAsync(agent, 1, Ct)).ShouldBe([recent]);
        (await Storage.VerifierRecords.ListMissedAsync(agent, 10, Ct)).ShouldBe([missed]);
    }

    private static VerifierRole Role(QxId agent) =>
        new(agent, VerifierRoleState.Active, "verifier_role_granted", At, "github:quorix-operator", 1, 12, At, At.AddDays(-3), "2026-06");

    private static VerifierTask Task(int slot, VerifierTaskState state, AttestedReport? report) =>
        new(slot, Samples.NewId(), Samples.NewId(), At, At.AddHours(72), state, report, report is null ? null : At.AddHours(5), report is null ? null : "c2FsdA");
}
