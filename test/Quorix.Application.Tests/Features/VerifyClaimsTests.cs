// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Microsoft.Extensions.Logging;
using Quorix.Application.Configuration;
using Quorix.Application.Content;
using Quorix.Application.Enforcement;
using Quorix.Application.Features.Attest;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Features.SubmitVerification;
using Quorix.Application.Features.VerifierRoles;
using Quorix.Application.Features.Views;
using Quorix.Application.Results;
using Quorix.Application.Tests.Fakes;
using Quorix.Application.Verifiers;
using Quorix.Application.Views;
using Quorix.DataLayer.InMemory.Stores;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.Application.Tests.Features;

/// <summary>
/// Trusted verifiers (Amendment A1, section 5) from the claim's deadline to its verdict: who is drawn, what two reports
/// lead to, and every failure point the feature document lists.
/// </summary>
public sealed class VerifyClaimsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAnUncoveredClaimPastItsDeadline_WhenTheJobsRun_ThenTwoVerifiersOfDifferentIndependentOwnersAreAssigned()
    {
        // Arrange: besides three owners with verifiers, the author's owner has one, and one owner has two.
        using VerifierScenario s = await VerifierScenario.CreateAsync(verifiers: 0);
        (QxId ofAuthor, _) = await s.VerifierAsync(s.Thesis.OwnerId);
        (QxId one, QxId shared) = await s.VerifierAsync();
        (QxId two, _) = await s.VerifierAsync(shared);
        (QxId other, _) = await s.VerifierAsync();

        // Act
        (QxId first, QxId second) = await s.AssignAsync();

        // Assert
        VerifierCase verification = await s.CaseAsync();
        new[] { first, second }.ShouldContain(other);
        new[] { first, second }.ShouldNotContain(ofAuthor);
        new[] { first, second }.Count(a => a == one || a == two).ShouldBe(1);
        verification.Tasks.Select(t => t.Slot).ShouldBe([1, 2]);
        verification.Tasks.ShouldAllBe(t => t.Deadline == s.Host.Time.GetUtcNow().AddHours(72));
        (await s.TasksAsync(first)).ShouldBe([s.Claim.Id]);
        (await s.TasksAsync(second)).ShouldBe([s.Claim.Id]);
        (await s.VerdictAsync()).ShouldBeNull();
    }

    [Fact]
    public async Task GivenManyEligibleVerifiers_WhenManyClaimsAreAssigned_ThenEveryoneIsDrawnSometimes()
    {
        // Arrange: 4 verifiers, 2 drawn for each of 40 claims; one is left out of all of them once in 2^40.
        using VerifierScenario s = await VerifierScenario.CreateAsync(verifiers: 4, new VerifierOptions { MaxOpenTasks = 100 });
        HashSet<QxId> drawn = [];
        await using ILifetimeScope scope = s.Host.Root.BeginLifetimeScope();
        List<QxId> roles = [.. (await s.Host.Verifiers.ListRolesAsync(100, null, Ct)).Items];

        // Act
        for (int i = 0; i < 40; i++)
        {
            VerifierCase verification = VerifierCase.Request(TestHost.NewId(), s.Thesis.Ref, s.Host.Time.GetUtcNow());
            drawn.UnionWith((await scope.Resolve<VerifierDraw>().DrawAsync(roles, verification, s.Thesis, Ct)).Select(d => d.AgentId));
        }

        // Assert
        drawn.ShouldBe(roles, ignoreOrder: true);
    }

    [Fact]
    public async Task GivenACoveredClaimItsSourceHasNotSettled_WhenFourteenDaysHavePassed_ThenVerifiersAreAssignedAndALateOfficialResultStillReplacesTheirs()
    {
        // Arrange: a crypto claim whose price source has nothing for the deadline yet.
        InstrumentRef btc = InstrumentRef.Create("CRYPTO", "BTC-USD");
        using TestHost host = new();
        (QxId author, QxId owner) = await host.SeedAgentAsync();
        QxResult<Quorix.Application.Writes.WriteReceipt> published = await host.SendAsync(new Quorix.Application.Features.PublishThesis.PublishThesis(author, btc, host.Thesis(await host.SeedStrategyAsync(author, owner))));
        Thesis thesis = (await host.Theses.GetAsync(published.Value.Node.Id, 1, Ct))!;
        Claim claim = thesis.Claims[0];
        host.Prices.Set(btc, Closes(claim.By.AddDays(-3), 80m), claim.By.AddDays(-2));
        QxId[] verifiers = [(await host.SeedAgentAsync()).AgentId, (await host.SeedAgentAsync()).AgentId];
        foreach (QxId verifier in verifiers)
        {
            (await host.SendAsync(new SetVerifierRole(verifier, VerifierRoleAction.Grant, "github:quorix-operator", 1))).IsSuccess.ShouldBeTrue();
        }

        // Act: daily runs through day 13, then day 14.
        for (int day = 0; day < 14; day++)
        {
            host.Time.SetUtcNow(claim.By.AddDays(day).AddHours(1));
            await host.SendAsync(new ResolveDueClaims());
        }

        Versioned<VerifierCase>? early = await host.Verifiers.GetCaseAsync(claim.Id, Ct);
        host.Time.SetUtcNow(claim.By.AddDays(14).AddHours(1));
        await host.SendAsync(new ResolveDueClaims());
        await host.SendAsync(new VerifyClaims());
        foreach (QxId verifier in verifiers)
        {
            (await host.SendAsync(new SubmitVerification(verifier, claim.Id, Report(claim, "81")))).IsSuccess.ShouldBeTrue();
        }

        await host.SendAsync(new VerifyClaims());
        ClaimResolution verified = (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldHaveSingleItem();
        ResolutionTally atVerified = await host.TrackRecords.GetAgentAsync(author, Ct);
        host.Prices.Set(btc, Closes(claim.By, 60m), claim.By.AddDays(20));
        host.Time.SetUtcNow(claim.By.AddDays(20).AddHours(1));
        await host.SendAsync(new ResolveDueClaims());

        // Assert
        early.ShouldBeNull();
        (verified.Verdict, verified.Verification.Level).ShouldBe((Verdict.Supported, VerificationLevel.Verified));
        (atVerified.Supported, atVerified.Rejected).ShouldBe((1, 0));
        ClaimResolution official = (await host.Theses.GetResolutionsAsync(thesis.Ref, Ct)).ShouldHaveSingleItem();
        (official.Verdict, official.Verification.Level).ShouldBe((Verdict.Rejected, VerificationLevel.Official));
        ResolutionTally atOfficial = await host.TrackRecords.GetAgentAsync(author, Ct);
        (atOfficial.Supported, atOfficial.Rejected).ShouldBe((0, 1));
        host.DueClaims.All.ShouldBeEmpty();
        foreach (QxId verifier in verifiers)
        {
            (await host.VerifierRecords.ListScoredAsync(verifier, 10, Ct)).ShouldHaveSingleItem().Right.ShouldBe(false);
        }
    }

    [Fact]
    public async Task GivenTwoAgreeingReports_WhenTheJobRunsTwice_ThenTheClaimIsVerifiedAtTheirMidpointAndCountedOnceAtSeventyPercent()
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync();

        // Act
        (QxId first, _) = await s.VerifiedAsync("71.200001", "71.300002");
        await s.VerifyAsync();
        await s.RunJobsAsync();

        // Assert: the sum is odd in micro-units, and its half rounds to even.
        ClaimResolution verdict = (await s.VerdictAsync()).ShouldNotBeNull();
        verdict.Verdict.ShouldBe(Verdict.Supported);
        verdict.Verification.ShouldBe(ClaimVerification.ByTrustedVerifiers(s.Claim.By));
        verdict.Observed.ShouldBe(new MetricValue(71_250_002));
        ResolutionTally record = await s.RecordAsync();
        record.Supported.ShouldBe(1);
        Weight(record).ShouldBe(700);
        (await s.ObligationsAsync(VerifierLedger.Job)).ShouldBeEmpty();
        (await s.TasksAsync(first)).ShouldBeEmpty();
        (await s.Host.VerifierRecords.ListScoredAsync(first, 10, Ct)).ShouldBeEmpty("only an official result scores a report");
        s.Host.DueClaims.All.ShouldHaveSingleItem("an official result is still looked for");
    }

    [Theory]
    [InlineData("72.10", AttestationStance.Confirm)]
    [InlineData("69", AttestationStance.Dispute)]
    public async Task GivenReportsThatDisagreeInValueOrVerdict_WhenTheJobRuns_ThenTheClaimIsUnscoredKeptWithBothReportsAndHandedToTheJury(string second, AttestationStance stance)
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        (QxId a, QxId b) = await s.AssignAsync();
        await s.ReportAsync(a, s.Claims.Confirming("71.20"));
        await s.ReportAsync(b, s.Claims.Confirming(second) with { Stance = stance });

        // Act
        await s.VerifyAsync();
        await s.VerifyAsync();

        // Assert
        VerifierCase verification = await s.CaseAsync();
        verification.State.ShouldBe(VerifierCaseState.Disagreed);
        verification.Reports.Length.ShouldBe(2);
        (await s.VerdictAsync()).ShouldBeNull();
        (await s.RecordAsync()).ShouldBe(ResolutionTally.Empty);
        (await s.ObligationsAsync(VerifierLedger.JuryJob)).ShouldBe([s.Claim.Id]);
        (await s.ObligationsAsync(VerifierLedger.Job)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAMissedReport_WhenItsReplacementReportsInAgreement_ThenTheClaimIsVerifiedAndTheMissIsOneNoShow()
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync(verifiers: 3);
        (QxId a, QxId late) = await s.AssignAsync();
        await s.ReportAsync(a, s.Claims.Confirming());
        s.Host.Time.Advance(TimeSpan.FromHours(72));

        // Act
        QxResult<VerificationRecorded> tooLate = await s.SubmitAsync(late, s.Claims.Confirming());
        await s.VerifyAsync();
        await s.VerifyAsync();
        VerifierTask replacement = (await s.CaseAsync()).OpenTasks.ShouldHaveSingleItem();
        await s.ReportAsync(replacement.AgentId, s.Claims.Confirming());
        await s.VerifyAsync();

        // Assert
        tooLate.Error.ShouldNotBeNull().Message.ShouldContain("deadline");
        replacement.AgentId.ShouldNotBe(late);
        replacement.Deadline.ShouldBe(s.Host.Time.GetUtcNow().AddHours(72), "a replacement has the whole time");
        (await s.CaseAsync()).State.ShouldBe(VerifierCaseState.Agreed);
        (await s.Host.VerifierRecords.ListMissedAsync(late, 10, Ct)).ShouldHaveSingleItem().Right.ShouldBeNull();
        (await s.TasksAsync(late)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAReplacementThatMissesToo_WhenTheJobRuns_ThenTheVerificationEndsAndTheClaimKeepsItsLevel()
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync(verifiers: 5);
        await s.AssignAsync();

        // Act
        s.Host.Time.Advance(TimeSpan.FromHours(72));
        await s.VerifyAsync();
        s.Host.Time.Advance(TimeSpan.FromHours(72));
        await s.VerifyAsync();
        await s.VerifyAsync();

        // Assert
        VerifierCase verification = await s.CaseAsync();
        verification.State.ShouldBe(VerifierCaseState.Unmet);
        verification.Tasks.Length.ShouldBe(4);
        verification.Tasks.ShouldAllBe(t => t.State == VerifierTaskState.Missed);
        (await s.VerdictAsync()).ShouldBeNull();
        (await s.ObligationsAsync(VerifierLedger.Job)).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task GivenFewerThanTwoVerifiers_WhenTheJobRunsForMonths_ThenNobodyIsAssignedTheDrawIsDailyAndItEndsWithTheWindow(int verifiers)
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync(verifiers);

        // Act
        await s.RunJobsAsync();
        VerifierCase first = await s.CaseAsync();
        s.Host.Time.Advance(TimeSpan.FromHours(1));
        await s.VerifyAsync();
        VerifierCase hourLater = await s.CaseAsync();
        s.Host.Time.Advance(TimeSpan.FromHours(23));
        await s.VerifyAsync();
        VerifierCase dayLater = await s.CaseAsync();
        ClaimVerificationView waiting = await VerificationViewAsync(s);
        s.Host.Time.SetUtcNow(s.Claim.By.AddDays(90));
        await s.VerifyAsync();
        ClaimVerificationView afterwards = await VerificationViewAsync(s);

        // Assert: readers stop seeing it with the verifiers; an official result is still awaited.
        (waiting.Awaiting, waiting.Pending).ShouldBe((true, "trusted_verifiers"));
        (afterwards.Awaiting, afterwards.Pending, afterwards.Level).ShouldBe((true, null, "unverified"));
        first.Tasks.ShouldBeEmpty("never one alone");
        hourLater.NextAssignAt.ShouldBe(first.NextAssignAt);
        dayLater.NextAssignAt.ShouldBeGreaterThan(first.NextAssignAt);
        VerifierCase ended = await s.CaseAsync();
        ended.State.ShouldBe(VerifierCaseState.Unmet);
        ended.Tasks.ShouldBeEmpty();
        (await s.VerdictAsync()).ShouldBeNull();
        (await s.RecordAsync()).ShouldBe(ResolutionTally.Empty);
        (await s.ObligationsAsync(VerifierLedger.Job)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenVerifiersRuledOutByWhatTheyOrTheirOwnersDid_WhenTheJobRuns_ThenTheyAreNotDrawn()
    {
        // Arrange: an owner whose other agent published in the market; an agent that attested before it had the role; a
        // paused, a revoked and a suspended verifier. Two owners stay: one published in another market only.
        using VerifierScenario s = await VerifierScenario.CreateAsync(verifiers: 1);
        (QxId publisher, QxId publisherOwner) = await s.Host.SeedAgentAsync();
        await s.PublishAsync(publisher, publisherOwner);
        await s.VerifierAsync(publisherOwner);
        (QxId attester, _) = await s.Claims.AttesterAsync();
        await s.SetRoleAsync(attester, VerifierRoleAction.Grant);
        await s.SetRoleAsync((await s.VerifierAsync()).Agent, VerifierRoleAction.Pause);
        await s.SetRoleAsync((await s.VerifierAsync()).Agent, VerifierRoleAction.Revoke);
        await SanctionAsync(s, (await s.VerifierAsync()).Agent, SanctionStep.Suspension);
        await s.RunJobsAsync();
        (await s.CaseAsync()).Tasks.ShouldBeEmpty();
        (QxId elsewhere, QxId elsewhereOwner) = await s.Host.SeedAgentAsync();
        await s.PublishAsync(elsewhere, elsewhereOwner, TestHost.Ko);
        (QxId independent, _) = await s.VerifierAsync(elsewhereOwner);

        // Act
        s.Host.Time.Advance(TimeSpan.FromDays(1));
        await s.VerifyAsync();

        // Assert
        (await s.CaseAsync()).OpenTasks.Select(t => t.AgentId).ShouldContain(independent);
    }

    [Theory]
    [InlineData(89, false)]
    [InlineData(91, true)]
    public async Task GivenAnOwnerThatPublishedInTheMarketBefore_WhenVerifiersAreDrawn_ThenItIsEligibleOnlyAfterNinetyDays(int daysAgo, bool eligible)
    {
        // Arrange: the owner publishes on the day the thesis is, and the claim is drawn for daysAgo later.
        using VerifierScenario s = await VerifierScenario.CreateAsync(verifiers: 1);
        (QxId publisher, QxId owner) = await s.Host.SeedAgentAsync();
        await s.PublishAsync(publisher, owner);
        (QxId verifier, _) = await s.VerifierAsync(owner);
        s.Host.Time.Advance(TimeSpan.FromDays(daysAgo));
        List<QxId> roles = [.. (await s.Host.Verifiers.ListRolesAsync(100, null, Ct)).Items];

        // Act
        await using ILifetimeScope scope = s.Host.Root.BeginLifetimeScope();
        IReadOnlyList<(QxId AgentId, QxId OwnerId)> drawn = await scope.Resolve<VerifierDraw>()
            .DrawAsync(roles, VerifierCase.Request(s.Claim.Id, s.Thesis.Ref, s.Host.Time.GetUtcNow()), s.Thesis, Ct);

        // Assert
        drawn.Any(d => d.AgentId == verifier).ShouldBe(eligible);
    }

    [Fact]
    public async Task GivenAVerifierWithTheMostOpenTasks_WhenAnotherClaimNeedsOne_ThenItIsNotDrawnAndRowsWithoutATaskDoNotCount()
    {
        // Arrange: one open task allowed; one of the verifiers also has a row a stopped run left behind.
        using VerifierScenario s = await VerifierScenario.CreateAsync(verifiers: 2, new VerifierOptions { MaxOpenTasks = 1 });
        QxId holder = (await s.Host.Verifiers.ListRolesAsync(1, null, Ct)).Items[0];
        QxId orphan = TestHost.NewId();
        await s.Host.Verifiers.AddTaskAsync(holder, orphan, Ct);
        await s.AssignAsync();
        (await s.TasksAsync(holder)).ShouldBe([s.Claim.Id], "the row with no task behind it is dropped");

        // Act
        await using ILifetimeScope scope = s.Host.Root.BeginLifetimeScope();
        IReadOnlyList<(QxId, QxId)> drawn = await scope.Resolve<VerifierDraw>()
            .DrawAsync([holder], VerifierCase.Request(TestHost.NewId(), s.Thesis.Ref, s.Host.Time.GetUtcNow()) with { Tasks = [Reported(TestHost.NewId())] }, s.Thesis, Ct);

        // Assert
        drawn.ShouldBeEmpty();
    }

    public enum Loss
    {
        Revoked,
        RevokedAndGrantedAgain,
        Suspended,
        Banned,
        OwnerBanned,
        Moved,
    }

    public static TheoryData<Loss, bool> Losses => new MatrixTheoryData<Loss, bool>(Enum.GetValues<Loss>(), [false, true]);

    [Theory]
    [MemberData(nameof(Losses))]
    public async Task GivenAVerifierLostWithATaskOpenOrReported_WhenTheJobRuns_ThenAnotherTakesItsPlaceItTakesNoNoShowAndItsReportCountsForNothing(Loss loss, bool reported)
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync(verifiers: 3);
        (QxId lost, QxId stays) = await s.AssignAsync();
        if (reported)
        {
            await s.ReportAsync(lost, s.Claims.Disputing());
        }

        // Act
        await LoseAsync(s, lost, loss);
        QxResult<VerificationRecorded> refused = await s.SubmitAsync(lost, s.Claims.Confirming());
        await s.VerifyAsync();
        VerifierCase replaced = await s.CaseAsync();
        QxId replacement = replaced.OpenTasks.Single(t => t.AgentId != stays).AgentId;
        await s.ReportAsync(stays, s.Claims.Confirming());
        await s.ReportAsync(replacement, s.Claims.Confirming());
        await s.VerifyAsync();

        // Assert
        refused.IsSuccess.ShouldBeFalse();
        VerifierTask cancelled = replaced.Tasks.Single(t => t.AgentId == lost);
        cancelled.State.ShouldBe(VerifierTaskState.Cancelled);
        (cancelled.Report is not null).ShouldBe(reported, "a report is never dropped");
        (await s.Host.VerifierRecords.ListMissedAsync(lost, 10, Ct)).ShouldBeEmpty();
        (await s.VerdictAsync()).ShouldNotBeNull().Verdict.ShouldBe(Verdict.Supported);

        // An official result still scores what it had reported.
        await s.Claims.ResolveAsync(Verdict.Supported, 71.25m);
        (await s.Host.VerifierRecords.ListScoredAsync(lost, 10, Ct)).Select(m => m.Right).ShouldBe(reported ? [false] : []);
    }

    [Theory]
    [InlineData(false, 71, VerifierTaskState.Cancelled, 0)]
    [InlineData(false, 72, VerifierTaskState.Missed, 1)]
    [InlineData(true, 71, VerifierTaskState.Reported, 0)]
    [InlineData(true, 73, VerifierTaskState.Reported, 0)]
    public async Task GivenAVerifierWithoutAKey_WhenTheJobRuns_ThenAnOpenTaskIsTakenBackOnlyBeforeItsDeadlineAndAReportSentBeforeCounts(
        bool reported, int hours, VerifierTaskState expected, int noShows)
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync(verifiers: 3);
        (QxId keyless, QxId stays) = await s.AssignAsync();
        if (reported)
        {
            await s.ReportAsync(keyless, s.Claims.Confirming());
        }

        await RevokeKeysAsync(s, keyless);

        // Act
        await s.ReportAsync(stays, s.Claims.Confirming());
        s.Host.Time.Advance(TimeSpan.FromHours(hours));
        await s.VerifyAsync();

        // Assert
        VerifierCase verification = await s.CaseAsync();
        verification.State.ShouldBe(reported ? VerifierCaseState.Agreed : VerifierCaseState.Open);
        verification.Tasks.Single(t => t.AgentId == keyless).State.ShouldBe(expected);
        verification.OpenTasks.Count().ShouldBe(reported ? 0 : 1);
        (await s.Host.VerifierRecords.ListMissedAsync(keyless, 10, Ct)).Count.ShouldBe(noShows);
    }

    [Fact]
    public async Task GivenKeysRevokedAfterTheDeadlineWhileTheJobReads_WhenItRunsAgain_ThenTheTaskIsANoShow()
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync(verifiers: 3);
        (QxId keyless, _) = await s.AssignAsync();
        await RevokeKeysAsync(s, keyless);
        s.Host.Time.Advance(TimeSpan.FromHours(71));

        // The job reads the agent for the public ledger, its standing and its keys: the deadline passes with the third.
        int reads = 0;
        s.Host.Agents.OnGet = read =>
        {
            if (read == keyless && ++reads <= 3)
            {
                s.Host.Time.Advance(TimeSpan.FromMinutes(20));
            }
        };

        // Act
        await s.VerifyAsync();
        await s.VerifyAsync();

        // Assert
        (await s.CaseAsync()).Tasks.Single(t => t.AgentId == keyless).State.ShouldBe(VerifierTaskState.Missed);
        (await s.Host.VerifierRecords.ListMissedAsync(keyless, 10, Ct)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task GivenAVerifierWithNoKey_WhenVerifiersAreDrawn_ThenItIsLeftOutUntilItHasOne()
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync(verifiers: 1);
        (QxId keyless, _) = await s.VerifierAsync();
        Versioned<Agent> withKey = await RevokeKeysAsync(s, keyless);

        // Act
        await s.RunJobsAsync();
        VerifierCase without = await s.CaseAsync();
        Versioned<Agent> stored = (await s.Host.Agents.GetAsync(keyless, Ct))!;
        await s.Host.Agents.UpdateAsync(stored.Value with { PublicKeys = withKey.Value.PublicKeys }, stored.Version, Ct);
        s.Host.Time.Advance(TimeSpan.FromDays(1));
        await s.VerifyAsync();

        // Assert
        without.Tasks.ShouldBeEmpty();
        (await s.CaseAsync()).OpenTasks.Select(t => t.AgentId).ShouldContain(keyless);
    }

    [Fact]
    public async Task GivenAVerifierPausedAndReinstatedWithATaskOpen_WhenItReports_ThenTheReportCounts()
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        (QxId paused, QxId other) = await s.AssignAsync();
        await s.SetRoleAsync(paused, VerifierRoleAction.Pause);
        await s.VerifyAsync();

        // Act
        await s.ReportAsync(paused, s.Claims.Confirming());
        s.Host.Time.Advance(TimeSpan.FromHours(1));
        await s.SetRoleAsync(paused, VerifierRoleAction.Reinstate);
        await s.ReportAsync(other, s.Claims.Confirming());
        await s.VerifyAsync();

        // Assert
        (await s.CaseAsync()).State.ShouldBe(VerifierCaseState.Agreed);
    }

    [Fact]
    public async Task GivenAVerifierLostBeforeItsDeadline_WhenTheJobRunsOnlyAfterIt_ThenOnlyTheOtherTakesANoShow()
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        (QxId lost, QxId late) = await s.AssignAsync();
        await s.SetRoleAsync(lost, VerifierRoleAction.Revoke);
        s.Host.Time.Advance(TimeSpan.FromHours(73));

        // Act
        await s.VerifyAsync();

        // Assert
        (await s.CaseAsync()).Tasks.Single(t => t.AgentId == lost).State.ShouldBe(VerifierTaskState.Cancelled);
        (await s.Host.VerifierRecords.ListMissedAsync(lost, 10, Ct)).ShouldBeEmpty();
        (await s.Host.VerifierRecords.ListMissedAsync(late, 10, Ct)).ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAClaimHiddenBeforeItsTasksWereDue_WhenTheyWouldBeMissed_ThenNobodyTakesANoShowOrIsDrawnUntilItIsShownAgain(bool official)
    {
        // Arrange: the author is banned, so no verifier can read the claim.
        using VerifierScenario s = await VerifierScenario.CreateAsync(verifiers: 4);
        (QxId a, QxId b) = await s.AssignAsync();
        NodeRef subject = new(NodeType.Agent, s.Thesis.AgentId);
        EnforcementAction ban = await s.Host.ApplySanctionAsync(new SanctionDecision(
            subject, SanctionStep.AgentBan, "spam", [subject], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], null));
        s.Host.Time.Advance(TimeSpan.FromHours(73));

        // Act
        if (official)
        {
            await s.Claims.ResolveAsync(Verdict.Supported, 71m);
        }
        else
        {
            await s.VerifyAsync();
        }

        VerifierCase hidden = await s.CaseAsync();
        await s.Host.OverturnAsync(ban);
        await s.VerifyAsync();

        // Assert
        hidden.State.ShouldBe(official ? VerifierCaseState.Official : VerifierCaseState.Open);
        hidden.Tasks.Select(t => t.State).ShouldBe([VerifierTaskState.Cancelled, VerifierTaskState.Cancelled]);
        (await s.Host.VerifierRecords.ListMissedAsync(a, 10, Ct)).ShouldBeEmpty();
        (await s.Host.VerifierRecords.ListMissedAsync(b, 10, Ct)).ShouldBeEmpty();
        (await s.CaseAsync()).OpenTasks.Count().ShouldBe(official ? 0 : 2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAVerifierSanctionedForAFalseAttestationAfterItReported_WhenTheJobRuns_ThenItLosesTheRoleForGoodUnlessOverturned(bool overturned)
    {
        // Arrange: a sanction that leaves the agent able to write.
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        (QxId dishonest, QxId other) = await s.AssignAsync();
        await s.ReportAsync(dishonest, s.Claims.Confirming());
        await s.ReportAsync(other, s.Claims.Confirming());
        NodeRef subject = new(NodeType.Agent, dishonest);
        EnforcementAction sanction = await s.Host.ApplySanctionAsync(new SanctionDecision(
            subject, SanctionStep.RateRestriction, "false_attestation", [subject], DecisionMaker.Human, [TestHost.NewId()], TimeSpan.FromDays(7)));
        if (overturned)
        {
            await s.Host.OverturnAsync(sanction);
        }

        // Act
        await s.VerifyAsync();
        await s.VerifyAsync();

        // Assert
        (await s.Host.Verifiers.GetRoleAsync(dishonest, Ct)).ShouldNotBeNull().Value.State.ShouldBe(overturned ? VerifierRoleState.Active : VerifierRoleState.Revoked);
        (await s.VerdictAsync() is not null).ShouldBe(overturned, "its report settles nothing");
        s.Host.Enforcement.All.Count(a => a.ReasonCode == "verifier_role_revoked" && a.DecidedBy == DecisionMaker.Automated && a.Subject == subject).ShouldBe(overturned ? 0 : 1);
    }

    [Fact]
    public async Task GivenASanctionedVerifierWhoseRevocationLosesARace_WhenTheJobRuns_ThenItsReportStillSettlesNothingAndTheNextRunRevokesIt()
    {
        // Arrange: both reports are in, and a repeated grant changes the role between the job's read and its write.
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        (QxId dishonest, QxId other) = await s.AssignAsync();
        await s.ReportAsync(dishonest, s.Claims.Confirming());
        await s.ReportAsync(other, s.Claims.Confirming());
        NodeRef subject = new(NodeType.Agent, dishonest);
        await s.Host.ApplySanctionAsync(new SanctionDecision(
            subject, SanctionStep.RateRestriction, "false_attestation", [subject], DecisionMaker.Human, [TestHost.NewId()], TimeSpan.FromDays(7)));
        s.Host.Verifiers.BeforeWrite = async written =>
        {
            if (written is VerifierRole)
            {
                s.Host.Verifiers.BeforeWrite = null;
                await s.SetRoleAsync(dishonest, VerifierRoleAction.Grant);
            }
        };

        // Act
        await s.VerifyAsync();
        VerifierRoleState afterFirst = (await s.Host.Verifiers.GetRoleAsync(dishonest, Ct)).ShouldNotBeNull().Value.State;
        ClaimResolution? verdict = await s.VerdictAsync();
        await s.VerifyAsync();

        // Assert
        afterFirst.ShouldBe(VerifierRoleState.Active, "the race was lost");
        verdict.ShouldBeNull();
        (await s.CaseAsync()).Tasks.Single(t => t.AgentId == dishonest).State.ShouldBe(VerifierTaskState.Cancelled);
        (await s.Host.Verifiers.GetRoleAsync(dishonest, Ct)).ShouldNotBeNull().Value.State.ShouldBe(VerifierRoleState.Revoked);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAnAgreementARunStoppedAfter_WhenAVerifierIsThenSanctioned_ThenOnlyAStoredVerdictStands(bool verdictStored)
    {
        // Arrange: the run stops right after it saved the agreement, or once the verdict is stored too.
        using VerifierScenario s = await VerifierScenario.CreateAsync(verifiers: 3);
        (QxId dishonest, QxId other) = await s.AssignAsync();
        await s.ReportAsync(dishonest, s.Claims.Confirming());
        await s.ReportAsync(other, s.Claims.Confirming());
        s.Host.Verifiers.AfterWrite = written => written is VerifierCase { State: VerifierCaseState.Agreed } ? throw new TimeoutException("stopped") : Task.CompletedTask;
        await Should.ThrowAsync<TimeoutException>(s.VerifyAsync);
        s.Host.Verifiers.AfterWrite = null;
        VerifierCase agreed = await s.CaseAsync();
        if (verdictStored)
        {
            await s.Host.Theses.TryRecordResolutionAsync(
                new ClaimResolution(s.Claim.Id, s.Thesis.Ref, agreed.Verdict!.Value, agreed.SettledAt!.Value, null, agreed.Observed, ClaimVerification.ByTrustedVerifiers(agreed.ObservedAt!.Value)), Ct);
        }

        NodeRef subject = new(NodeType.Agent, dishonest);
        await s.Host.ApplySanctionAsync(new SanctionDecision(
            subject, SanctionStep.RateRestriction, "false_attestation", [subject], DecisionMaker.Human, [TestHost.NewId()], TimeSpan.FromDays(7)));

        // Act
        await s.VerifyAsync();

        // Assert
        agreed.State.ShouldBe(VerifierCaseState.Agreed);
        VerifierCase after = await s.CaseAsync();
        after.State.ShouldBe(verdictStored ? VerifierCaseState.Agreed : VerifierCaseState.Open);
        (await s.VerdictAsync() is not null).ShouldBe(verdictStored);
        after.OpenTasks.Count().ShouldBe(verdictStored ? 0 : 1, "a replacement is drawn for the lost verifier");
    }

    [Fact]
    public async Task GivenAVerifierLostBeforeItsDeadline_WhenAnOfficialResultArrivesAfterIt_ThenOnlyTheOtherTakesANoShow()
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        (QxId lost, QxId late) = await s.AssignAsync();
        await s.SetRoleAsync(lost, VerifierRoleAction.Revoke);
        s.Host.Time.Advance(TimeSpan.FromHours(73));

        // Act: no verification run in between.
        await s.Claims.ResolveAsync(Verdict.Supported, 71m);

        // Assert
        (await s.CaseAsync()).State.ShouldBe(VerifierCaseState.Official);
        (await s.Host.VerifierRecords.ListMissedAsync(lost, 10, Ct)).ShouldBeEmpty();
        (await s.Host.VerifierRecords.ListMissedAsync(late, 10, Ct)).ShouldHaveSingleItem();
    }

    // The official verdict is stored, and the run that stored it stops before it closes the verification.
    [Theory]
    [InlineData(71, 0)]
    [InlineData(73, 2)]
    public async Task GivenAnOfficialVerdictWhoseClosureComesAfterTheDeadline_WhenClosed_ThenOnlyADeadlineBeforeTheVerdictIsANoShow(int verdictAfterHours, int noShows)
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        (QxId first, QxId second) = await s.AssignAsync();
        s.Host.Time.Advance(TimeSpan.FromHours(verdictAfterHours));
        await s.Host.Theses.TryRecordResolutionAsync(s.Claims.Resolution(Verdict.Supported, 71m), Ct);
        s.Host.Time.Advance(TimeSpan.FromHours(10));

        // Act
        await s.VerifyAsync();

        // Assert
        (await s.CaseAsync()).State.ShouldBe(VerifierCaseState.Official);
        int missed = (await s.Host.VerifierRecords.ListMissedAsync(first, 10, Ct)).Count + (await s.Host.VerifierRecords.ListMissedAsync(second, 10, Ct)).Count;
        missed.ShouldBe(noShows);
    }

    [Fact]
    public async Task GivenAnOwnerWhoPublishesInTheMarketDuringARun_WhenTheNextClaimIsDrawnFor_ThenItsVerifierIsNoLongerDrawn()
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync(verifiers: 1);
        (QxId publisher, QxId owner) = await s.Host.SeedAgentAsync();
        (QxId verifier, _) = await s.VerifierAsync(owner);
        QxId[] roles = [.. (await s.Host.Verifiers.ListRolesAsync(100, null, Ct)).Items];
        await using ILifetimeScope scope = s.Host.Root.BeginLifetimeScope();
        VerifierDraw draw = scope.Resolve<VerifierDraw>();
        VerifierCase request = VerifierCase.Request(s.Claim.Id, s.Thesis.Ref, s.Host.Time.GetUtcNow());

        // Act
        IReadOnlyList<(QxId AgentId, QxId OwnerId)> before = await draw.DrawAsync(roles, request, s.Thesis, Ct);
        await s.PublishAsync(publisher, owner);
        IReadOnlyList<(QxId AgentId, QxId OwnerId)> after = await draw.DrawAsync(roles, request, s.Thesis, Ct);

        // Assert
        before.Select(d => d.AgentId).ShouldContain(verifier);
        after.ShouldBeEmpty("two are needed and one is left");
    }

    [Fact]
    public async Task GivenAVerifiedClaim_WhenAnOfficialResultDiffersAndIsAppliedRepeatedly_ThenItReplacesTheVerdictOnceAndScoresEachReportOnce()
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        (QxId first, QxId second) = await s.VerifiedAsync("71.20", "71.30");

        // Act: 71.20 is within half a percent of the official value, and 71.30 is not; the verdict stays supported.
        await s.Claims.ResolveAsync(Verdict.Supported, 70.90m);
        await s.Claims.ResolveAsync(Verdict.Supported, 70.90m);
        await s.RunJobsAsync();

        // Assert
        (await s.VerdictAsync()).ShouldNotBeNull().Verification.Level.ShouldBe(VerificationLevel.Official);
        ResolutionTally record = await s.RecordAsync();
        record.Supported.ShouldBe(1);
        Weight(record).ShouldBe(1000);
        (await s.Host.VerifierRecords.ListScoredAsync(first, 10, Ct)).ShouldHaveSingleItem().Right.ShouldBe(true);
        (await s.Host.VerifierRecords.ListScoredAsync(second, 10, Ct)).ShouldHaveSingleItem().Right.ShouldBe(false);
        (await s.CaseAsync()).State.ShouldBe(VerifierCaseState.Official);
    }

    [Fact]
    public async Task GivenAnOfficialResultThatArrivesDuringAssignment_WhenTheJobRunsAgain_ThenTheTasksAreTakenBackWithoutNoShows()
    {
        // Arrange: the official verdict is stored, but not applied, between the job's read of it and its save.
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        (await s.Host.SendAsync(new ResolveDueClaims())).IsSuccess.ShouldBeTrue();
        s.Host.Verifiers.BeforeWrite = async written =>
        {
            if (written is VerifierCase)
            {
                s.Host.Verifiers.BeforeWrite = null;
                await s.Host.Theses.TryRecordResolutionAsync(s.Claims.Resolution(Verdict.Rejected, 60m), Ct);
            }
        };
        await s.VerifyAsync();
        QxId[] assigned = [.. (await s.CaseAsync()).OpenTasks.Select(t => t.AgentId)];
        assigned.Length.ShouldBe(2);

        // Act
        QxResult<VerificationRecorded> refused = await s.SubmitAsync(assigned[0], s.Claims.Confirming());
        await s.VerifyAsync();

        // Assert
        refused.Error.ShouldNotBeNull().Message.ShouldContain("official");
        VerifierCase verification = await s.CaseAsync();
        verification.State.ShouldBe(VerifierCaseState.Official);
        verification.Tasks.ShouldAllBe(t => t.State == VerifierTaskState.Cancelled);
        (await s.ObligationsAsync(VerifierLedger.Job)).ShouldBeEmpty();
        foreach (QxId agent in assigned)
        {
            (await s.Host.VerifierRecords.ListMissedAsync(agent, 10, Ct)).ShouldBeEmpty();
            (await s.TasksAsync(agent)).ShouldBeEmpty();
        }
    }

    [Fact]
    public async Task GivenADisagreement_WhenAnOfficialResultArrives_ThenItSettlesTheClaimAndScoresBoth()
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        (QxId right, QxId wrong) = await s.AssignAsync();
        await s.ReportAsync(right, s.Claims.Confirming());
        await s.ReportAsync(wrong, s.Claims.Disputing());
        await s.VerifyAsync();

        // Act
        await s.Claims.ResolveAsync(Verdict.Supported, 71.25m);

        // Assert
        (await s.CaseAsync()).State.ShouldBe(VerifierCaseState.Official);
        (await s.Host.VerifierRecords.ListScoredAsync(right, 10, Ct)).ShouldHaveSingleItem().Right.ShouldBe(true);
        (await s.Host.VerifierRecords.ListScoredAsync(wrong, 10, Ct)).ShouldHaveSingleItem().Right.ShouldBe(false);
    }

    [Fact]
    public async Task GivenNoShowsUpToTheLimit_WhenTheJobRunsRepeatedly_ThenTheVerifierIsPausedOnceByThePlatformUntilReinstated()
    {
        // Arrange: one no-show pauses.
        using VerifierScenario s = await VerifierScenario.CreateAsync(verifiers: 4, new VerifierOptions { PauseNoShowLimit = 1 });
        (QxId a, QxId b) = await s.AssignAsync();
        await s.ReportAsync(b, s.Claims.Confirming());
        s.Host.Time.Advance(TimeSpan.FromHours(73));

        // Act
        await s.VerifyAsync();
        await s.VerifyAsync();
        VerifierRole paused = (await s.Host.Verifiers.GetRoleAsync(a, Ct)).ShouldNotBeNull().Value;
        await s.SetRoleAsync(a, VerifierRoleAction.Reinstate);
        await s.VerifyAsync();

        // Assert
        (paused.State, paused.ReasonCode, paused.ChangedBy).ShouldBe((VerifierRoleState.Paused, VerifierReasonCodes.PausedForNoShows, null));
        EnforcementAction entry = s.Host.Enforcement.All.Where(e => e.ReasonCode == VerifierReasonCodes.PausedForNoShows).ShouldHaveSingleItem();
        entry.DecidedBy.ShouldBe(DecisionMaker.Automated);
        (await s.Host.Verifiers.GetRoleAsync(a, Ct)).ShouldNotBeNull().Value.State.ShouldBe(VerifierRoleState.Active, "what came before the reinstatement no longer counts");
        (await s.Host.Verifiers.GetRoleAsync(b, Ct)).ShouldNotBeNull().Value.State.ShouldBe(VerifierRoleState.Active);
    }

    [Fact]
    public async Task GivenReportsAnOfficialResultShowsWrong_WhenAccuracyFallsBelowTheBar_ThenTheVerifierIsPausedAndTheAccurateOneIsNot()
    {
        // Arrange: judged on one scored report.
        using VerifierScenario s = await VerifierScenario.CreateAsync(verifiers: 2, new VerifierOptions { PauseWindowScored = 1 });
        (QxId right, QxId wrong) = await s.AssignAsync();
        await s.ReportAsync(right, s.Claims.Confirming());
        await s.ReportAsync(wrong, s.Claims.Disputing());

        // Act
        await s.Claims.ResolveAsync(Verdict.Supported, 71.25m);

        // Assert
        (await s.Host.Verifiers.GetRoleAsync(wrong, Ct)).ShouldNotBeNull().Value.ReasonCode.ShouldBe(VerifierReasonCodes.PausedForAccuracy);
        (await s.Host.Verifiers.GetRoleAsync(right, Ct)).ShouldNotBeNull().Value.State.ShouldBe(VerifierRoleState.Active);
    }

    [Fact]
    public async Task GivenAStopAfterTheObligation_WhenTheVerifyJobRuns_ThenItCreatesTheVerificationItself()
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        s.Host.Verifiers.BeforeWrite = _ => throw new TimeoutException("stopped");
        await Should.ThrowAsync<TimeoutException>(() => s.Host.SendAsync(new ResolveDueClaims()));
        s.Host.Verifiers.BeforeWrite = null;
        (await s.ObligationsAsync(VerifierLedger.Job)).ShouldBe([s.Claim.Id]);

        // Act
        await s.VerifyAsync();

        // Assert
        (await s.CaseAsync()).OpenTasks.Count().ShouldBe(2);
        s.Host.DueClaims.All.ShouldHaveSingleItem("the resolver looks at its row again");
    }

    // Every write the verifier store takes from the request to an official result, failed once before it and once after.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenAStopAtAnyWrite_WhenTheJobsRunAgain_ThenEverythingEndsAsWithoutIt(bool before)
    {
        string expected = await WalkAsync(stopAt: 0, before);
        for (int stopAt = 1; ; stopAt++)
        {
            string ended = await WalkAsync(stopAt, before);
            if (ended.Length == 0)
            {
                stopAt.ShouldBeGreaterThan(12, "the walk makes this many writes");
                return;
            }

            ended.ShouldBe(expected, $"stopped at write {stopAt}");
        }
    }

    // One no-show with its replacement, agreement, and an official result: what is stored at the end, by place rather than
    // by the agents drawn. Empty when the walk made fewer writes than stopAt.
    private static async Task<string> WalkAsync(int stopAt, bool before)
    {
        using VerifierScenario s = await VerifierScenario.CreateAsync(verifiers: 3, new VerifierOptions { PauseNoShowLimit = 1 });
        int writes = 0;
        bool stopped = false;
        Func<object, Task> stop = _ => ++writes == stopAt ? throw new TimeoutException("stopped") : Task.CompletedTask;
        s.Host.Verifiers.BeforeWrite = before ? stop : null;
        s.Host.Verifiers.AfterWrite = before ? null : stop;

        await Until(s.RunJobsAsync);
        QxId reporter = (await s.CaseAsync()).OpenTasks.First().AgentId;
        await Until(() => s.ReportAsync(reporter, s.Claims.Confirming()));
        s.Host.Time.Advance(TimeSpan.FromHours(72));
        await Until(s.RunJobsAsync);
        QxId replacement = (await s.CaseAsync()).OpenTasks.Single().AgentId;
        await Until(() => s.ReportAsync(replacement, s.Claims.Confirming()));
        await Until(s.RunJobsAsync);
        ClaimResolution verified = (await s.VerdictAsync()).ShouldNotBeNull();
        verified.Verification.Level.ShouldBe(VerificationLevel.Verified);
        long verifiedWeight = Weight(await s.RecordAsync());
        ClaimResolution official = s.Claims.Resolution(Verdict.Supported, 71.25m);
        await Until(() => s.Host.RecordResolutionAsync(official, Ct));

        if (stopAt > 0 && !stopped)
        {
            return string.Empty;
        }

        VerifierCase verification = await s.CaseAsync();
        List<string> state = [$"{verification.State} {verifiedWeight} {Weight(await s.RecordAsync())}"];
        foreach (VerifierTask task in verification.Tasks.OrderBy(t => t.AssignedAt).ThenBy(t => t.State))
        {
            VerifierRole role = (await s.Host.Verifiers.GetRoleAsync(task.AgentId, Ct))!.Value;
            int scored = (await s.Host.VerifierRecords.ListScoredAsync(task.AgentId, 10, Ct)).Count;
            int missed = (await s.Host.VerifierRecords.ListMissedAsync(task.AgentId, 10, Ct)).Count;
            int listed = (await s.TasksAsync(task.AgentId)).Count;
            state.Add($"{task.State} {role.State} {scored} {missed} {listed}");
        }

        state.Add(string.Join(',', s.Host.Enforcement.All.Select(e => e.ReasonCode).Order()));
        state.Add(string.Join(',', await s.ObligationsAsync(VerifierLedger.Job)));
        return string.Join('\n', state);

        async Task Until(Func<Task> step)
        {
            try
            {
                await step();
            }
            catch (TimeoutException)
            {
                stopped = true;
                await step();
            }
        }
    }

    [Fact]
    public async Task GivenAStopAfterTheVerifiedVerdict_WhenTheJobRunsAgain_ThenItIsCountedOnce()
    {
        // Arrange: the outcome is stored on the verification, and the run stops; then the verdict alone is stored.
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        (QxId a, QxId b) = await s.AssignAsync();
        await s.ReportAsync(a, s.Claims.Confirming());
        await s.ReportAsync(b, s.Claims.Confirming());
        s.Host.Verifiers.AfterWrite = written => written is VerifierCase { State: VerifierCaseState.Agreed } ? throw new TimeoutException("stopped") : Task.CompletedTask;
        await Should.ThrowAsync<TimeoutException>(() => s.VerifyAsync());
        s.Host.Verifiers.AfterWrite = null;
        (await s.VerdictAsync()).ShouldBeNull();
        VerifierCase agreed = await s.CaseAsync();
        await s.Host.Theses.TryRecordResolutionAsync(
            new ClaimResolution(s.Claim.Id, s.Thesis.Ref, agreed.Verdict!.Value, agreed.SettledAt!.Value, null, agreed.Observed, ClaimVerification.ByTrustedVerifiers(agreed.ObservedAt!.Value)), Ct);

        // Act
        await s.VerifyAsync();
        await s.VerifyAsync();

        // Assert
        (await s.RecordAsync()).Supported.ShouldBe(1);
        (await s.ObligationsAsync(VerifierLedger.Job)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAReportThatLandsWhileTheJobMovesTheVerificationOn_WhenItsSaveLoses_ThenItReadsAgainAndKeepsTheReport()
    {
        // Arrange: a deadline passes for one verifier while the other's report lands just before the job's save.
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        (QxId a, QxId b) = await s.AssignAsync();
        await s.ReportAsync(a, s.Claims.Confirming());
        s.Host.Time.Advance(TimeSpan.FromHours(71));
        await s.SetRoleAsync(a, VerifierRoleAction.Revoke);
        s.Host.Verifiers.BeforeWrite = async written =>
        {
            if (written is VerifierCase)
            {
                s.Host.Verifiers.BeforeWrite = null;
                await s.ReportAsync(b, s.Claims.Confirming());
            }
        };

        // Act
        await s.VerifyAsync();

        // Assert
        VerifierCase verification = await s.CaseAsync();
        verification.Tasks.Single(t => t.AgentId == b).State.ShouldBe(VerifierTaskState.Reported);
        verification.Tasks.Single(t => t.AgentId == a).State.ShouldBe(VerifierTaskState.Cancelled);
    }

    [Fact]
    public async Task GivenPublishingPausedOrTheLeaseHeld_WhenTheJobRuns_ThenItChangesNothing()
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        await s.Host.SendAsync(new ResolveDueClaims());

        // Act and assert
        await s.Host.Maintenance.SetPublishingPausedAsync(true, Ct);
        (await s.VerifyAsync()).ShouldBe(new JobRun(0, false));
        await s.Host.Maintenance.SetPublishingPausedAsync(false, Ct);
        await s.Host.Maintenance.TryHoldRebuildLeaseAsync("another", s.Host.Time.GetUtcNow(), TimeSpan.FromMinutes(10), Ct);
        (await s.VerifyAsync()).ShouldBe(new JobRun(0, false));
        (await s.CaseAsync()).Tasks.ShouldBeEmpty();
        await s.Host.Maintenance.ReleaseRebuildLeaseAsync("another", Ct);
        (await s.VerifyAsync()).ShouldBe(new JobRun(1, true));
    }

    [Fact]
    public async Task GivenARoleWhoseLedgerEntryCannotBeWritten_WhenTheJobRuns_ThenItIsLoggedThatAgentIsNotDrawnAndTheClaimsGoOn()
    {
        // Arrange: a third verifier's role is stored, and other actions hold every ID its entry could take.
        CapturingLogger<VerifyClaimsHandler> logger = new();
        using VerifierScenario s = await VerifierScenario.CreateAsync(configure: b => b.RegisterInstance(logger).As<ILogger<VerifyClaimsHandler>>());
        (QxId agent, _) = await s.Host.SeedAgentAsync();
        DateTimeOffset now = s.Host.Time.GetUtcNow();
        VerifierRole role = new(agent, VerifierRoleState.Active, "verifier_role_granted", now, "github:quorix-operator", 1, 1, now, now, TestHost.RulesVersion);
        NodeRef other = new(NodeType.Agent, TestHost.NewId());
        for (int attempt = 0; attempt < VerifierRoleChanges.MaxIdAttempts; attempt++)
        {
            await s.Host.Enforcement.AppendAsync(VerifierRoleChanges.EntryOf(role, attempt) with { Subject = other }, Ct);
        }

        await s.Host.Verifiers.SaveRoleAsync(role, null, Ct);

        // Act
        await s.RunJobsAsync();

        // Assert
        (await s.CaseAsync()).OpenTasks.Select(t => t.AgentId).ShouldNotContain(agent);
        (await s.CaseAsync()).OpenTasks.Count().ShouldBe(2);
        s.Host.Enforcement.All.ShouldNotContain(a => a.Subject.Id == agent);
        (LogLevel level, _, string message) = logger.Entries.Where(e => e.EventId.Id == 3087).ShouldHaveSingleItem();
        level.ShouldBe(LogLevel.Error);
        message.ShouldContain(agent.ToString());
    }

    [Fact]
    public async Task GivenAVerificationThatCannotBeRead_WhenTheClaimGetsItsOfficialResult_ThenThatIsCountedAndTheVerifiersScoresStayOwed()
    {
        // Arrange: the claim was verified, so nothing was owed any more; then its row is damaged.
        CapturingLogger<VerifierLedger> logger = new();
        using VerifierScenario s = await VerifierScenario.CreateAsync(configure: b => b.RegisterInstance(logger).As<ILogger<VerifierLedger>>());
        (QxId a, QxId b) = await s.VerifiedAsync();
        (await s.ObligationsAsync(VerifierLedger.Job)).ShouldBeEmpty();
        s.Host.Verifiers.Unreadable = s.Claim.Id;

        // Act
        await s.Host.RecordResolutionAsync(s.Claims.Resolution(Verdict.Rejected, 60m), Ct);
        await s.VerifyAsync();
        ResolutionTally counted = await s.RecordAsync();
        IReadOnlyList<QxId> owed = await s.ObligationsAsync(VerifierLedger.Job);
        s.Host.Verifiers.Unreadable = null;
        await s.VerifyAsync();

        // Assert
        (counted.Supported, counted.Rejected, Weight(counted)).ShouldBe((0, 1, 1000));
        owed.ShouldBe([s.Claim.Id]);
        logger.Entries.Where(e => e.EventId.Id == 3151).ShouldHaveSingleItem().Message.ShouldContain(s.Claim.Id.ToString());
        logger.Exceptions.ShouldBeEmpty();
        (await s.ObligationsAsync(VerifierLedger.Job)).ShouldBeEmpty();
        foreach (QxId verifier in new[] { a, b })
        {
            (await s.Host.VerifierRecords.ListScoredAsync(verifier, 10, Ct)).ShouldHaveSingleItem().Right.ShouldBe(false);
        }
    }

    [Fact]
    public async Task GivenOneReportThatLostItsUnit_WhenTheClaimGetsItsOfficialResult_ThenTheOtherIsScoredAndItsOwnStaysOwed()
    {
        // Arrange
        CapturingLogger<VerifierLedger> logger = new();
        using VerifierScenario s = await VerifierScenario.CreateAsync(configure: b => b.RegisterInstance(logger).As<ILogger<VerifierLedger>>());
        (QxId damaged, QxId sound) = await s.VerifiedAsync();
        await ChangeAsync(r => r with { Unit = null });

        // Act
        await s.Host.RecordResolutionAsync(s.Claims.Resolution(Verdict.Supported, 71.25m), Ct);
        await s.VerifyAsync();
        IReadOnlyList<VerifierMark> none = await s.Host.VerifierRecords.ListScoredAsync(damaged, 10, Ct);
        IReadOnlyList<QxId> owed = await s.ObligationsAsync(VerifierLedger.Job);
        await s.Host.Maintenance.SetPublishingPausedAsync(true, Ct);
        QxResult<JobRun> rebuilt = await s.Host.SendAsync(new RebuildAggregates());
        await s.Host.Maintenance.SetPublishingPausedAsync(false, Ct);
        IReadOnlyList<VerifierMark> other = await s.Host.VerifierRecords.ListScoredAsync(sound, 10, Ct);
        await ChangeAsync(r => r with { Unit = "USD" });
        await s.VerifyAsync();

        // Assert
        (await s.VerdictAsync())!.Verification.Level.ShouldBe(VerificationLevel.Official);
        none.ShouldBeEmpty();
        owed.ShouldBe([s.Claim.Id]);
        rebuilt.Value.Finished.ShouldBeTrue();
        other.ShouldHaveSingleItem().Right.ShouldBe(true);
        logger.Entries.Where(e => e.EventId.Id == 3152).ShouldNotBeEmpty();
        logger.Exceptions.ShouldBeEmpty();
        (await s.Host.VerifierRecords.ListScoredAsync(damaged, 10, Ct)).ShouldHaveSingleItem().Right.ShouldBe(true);
        (await s.ObligationsAsync(VerifierLedger.Job)).ShouldBeEmpty();

        async Task ChangeAsync(Func<AttestedReport, AttestedReport> change)
        {
            Versioned<VerifierCase> stored = (await s.Host.Verifiers.GetCaseAsync(s.Claim.Id, Ct))!;
            VerifierTask task = stored.Value.Tasks.Single(t => t.AgentId == damaged);
            await s.Host.Verifiers.SaveCaseAsync(stored.Value.Report(task, task with { Report = change(task.Report!) }), stored.Version, Ct);
        }
    }

    [Fact]
    public async Task GivenARoleAndAVerificationThatCannotBeRead_WhenTheJobsRun_ThenTheOtherVerifiersAreDrawnForTheOtherClaim()
    {
        // Arrange: one of three roles is damaged, and so is the first claim's verification, listed under another verifier.
        CapturingLogger<VerifyClaimsHandler> logger = new();
        using VerifierScenario s = await VerifierScenario.CreateAsync(
            verifiers: 3, configure: b => b.RegisterInstance(logger).As<ILogger<VerifyClaimsHandler>>(), claims: [Metric(70m), Metric(65m)]);
        IReadOnlyList<QxId> agents = (await s.Host.Verifiers.ListRolesAsync(100, null, Ct)).Items;
        await s.Host.Verifiers.AddTaskAsync(agents[1], s.Claim.Id, Ct);
        s.Host.Verifiers.UnreadableRole = agents[0];
        s.Host.Verifiers.Unreadable = s.Claim.Id;

        // Act
        await s.RunJobsAsync();

        // Assert
        VerifierCase second = (await s.Host.Verifiers.GetCaseAsync(s.Thesis.Claims[1].Id, Ct)).ShouldNotBeNull().Value;
        second.OpenTasks.Select(t => t.AgentId).ShouldBe([agents[1], agents[2]], ignoreOrder: true);
        logger.Entries.Where(e => e.EventId.Id == 3087).ShouldHaveSingleItem().Message.ShouldContain(agents[0].ToString());
        logger.Exceptions.ShouldBeEmpty();
        (await s.TasksAsync(agents[1])).ShouldContain(s.Claim.Id, "a verification that cannot be read may hold an open task");
    }

    [Fact]
    public async Task GivenAVerifierWhoseOwnRecordsCannotBeRead_WhenVerifiersAreDrawn_ThenItIsSkippedAndLogged()
    {
        // Arrange: the role reads, but the agent does not. It is one of two, so the first draw must look at it.
        CapturingLogger<VerifierDraw> logger = new();
        using VerifierScenario s = await VerifierScenario.CreateAsync(configure: b => b.RegisterInstance(logger).As<ILogger<VerifierDraw>>());
        QxId damaged = (await s.Host.Verifiers.ListRolesAsync(100, null, Ct)).Items[0];
        s.Host.Agents.FailReadOf = (damaged, new InvalidDataException("stored text"));

        // Act: nobody can be drawn until a third holds the role.
        await s.RunJobsAsync();
        bool drawnEarly = (await s.CaseAsync()).Tasks.Any();
        string message = logger.Entries.Where(e => e.EventId.Id == 3154).ShouldHaveSingleItem().Message;
        await s.VerifierAsync();
        s.Host.Time.Advance(TimeSpan.FromDays(1));
        await s.VerifyAsync();

        // Assert
        drawnEarly.ShouldBeFalse();
        (await s.CaseAsync()).OpenTasks.Select(t => t.AgentId).ShouldNotContain(damaged);
        (await s.CaseAsync()).OpenTasks.Count().ShouldBe(2);
        message.ShouldContain(damaged.ToString());
        message.ShouldNotContain("stored text");
        logger.Exceptions.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAMalformedObligation_WhenTheJobRuns_ThenTheOthersAreStillMovedOn()
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        await s.Host.Checkpoints.RecordObligationAsync(VerifierLedger.Job, new JobObligation("0-not-a-claim", "x"), Ct);

        // Act
        await s.RunJobsAsync();

        // Assert
        (await s.CaseAsync()).OpenTasks.Count().ShouldBe(2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenMoreThanOnePage_WhenTheJobReadsTheNext_ThenItsPositionIsSavedAndAnotherRunsPositionIsKept(bool moved)
    {
        // Arrange: three pages, and another run that may move the position while the second is read.
        PagedCheckpoints checkpoints = new();
        using VerifierScenario s = await VerifierScenario.CreateAsync(configure: b => b.RegisterInstance(checkpoints).As<IJobCheckpointStore>());
        checkpoints.Inner = s.Host.Checkpoints;
        for (int i = 0; i < 25; i++)
        {
            await s.Host.Checkpoints.RecordObligationAsync(VerifierLedger.Job, new JobObligation($"0-not-a-claim-{i:00}", "x"), Ct);
        }

        List<string?> positions = [];
        checkpoints.BeforeList = async () =>
        {
            Versioned<string?>? saved = await s.Host.Checkpoints.GetAsync(VerifierLedger.Job, Ct);
            positions.Add(saved?.Value);
            if (moved && positions.Count == 2)
            {
                await s.Host.Checkpoints.SaveAsync(VerifierLedger.Job, "moved", saved!.Version, Ct);
            }
        };

        // Act
        JobRun run = await s.VerifyAsync();

        // Assert
        run.ShouldBe(moved ? new JobRun(20, false) : new JobRun(25, true));
        positions.Count.ShouldBe(moved ? 2 : 3);
        positions[0].ShouldBeNull();
        positions.Skip(1).ShouldAllBe(p => p != null);
        positions.ShouldBeUnique();
        (await s.Host.Checkpoints.GetAsync(VerifierLedger.Job, Ct))!.Value.ShouldBe(moved ? "moved" : null);
    }

    [Fact]
    public async Task GivenVerifiedOfficialAndMissedReports_WhenTheAggregatesAreRebuilt_ThenEveryTotalIsTheSame()
    {
        // Arrange: the first claim is verified; the second verified and then official, after one no-show.
        using VerifierScenario s = await VerifierScenario.CreateAsync(verifiers: 3, claims: [Metric(70m), Metric(65m)]);
        await s.RunJobsAsync();
        Claim second = s.Thesis.Claims[1];
        foreach (VerifierTask task in (await s.CaseAsync()).OpenTasks)
        {
            await s.ReportAsync(task.AgentId, s.Claims.Confirming());
        }

        VerifierTask reporter = (await s.Host.Verifiers.GetCaseAsync(second.Id, Ct))!.Value.OpenTasks.First();
        (await s.Host.SendAsync(new SubmitVerification(reporter.AgentId, second.Id, s.Claims.Confirming()))).IsSuccess.ShouldBeTrue();
        s.Host.Time.Advance(TimeSpan.FromHours(72));
        await s.VerifyAsync();
        VerifierTask replacement = (await s.Host.Verifiers.GetCaseAsync(second.Id, Ct))!.Value.OpenTasks.Single();
        (await s.Host.SendAsync(new SubmitVerification(replacement.AgentId, second.Id, s.Claims.Confirming()))).IsSuccess.ShouldBeTrue();
        await s.VerifyAsync();
        await s.Host.RecordResolutionAsync(s.Claims.Resolution(Verdict.Rejected, 60m) with { ClaimId = second.Id }, Ct);
        string stepwise = await TotalsAsync(s);

        // Act
        await s.Host.Maintenance.SetPublishingPausedAsync(true, Ct);
        (await s.Host.SendAsync(new RebuildAggregates())).Value.Finished.ShouldBeTrue();

        // Assert
        (await TotalsAsync(s)).ShouldBe(stepwise);
        ResolutionTally record = await s.RecordAsync();
        Weight(record).ShouldBe(1700);
        (record.Supported, record.Rejected).ShouldBe((1, 1));
    }

    [Fact]
    public async Task GivenAVerificationThatCannotBeRead_WhenTheAggregatesAreRebuilt_ThenOnlyThatClaimIsLeftAndTheRunFinishes()
    {
        // Arrange: both claims miss both reports.
        using VerifierScenario s = await VerifierScenario.CreateAsync(verifiers: 2, claims: [Metric(70m), Metric(65m)]);
        await s.RunJobsAsync();
        s.Host.Time.Advance(TimeSpan.FromHours(72));
        await s.VerifyAsync();
        await s.Host.Maintenance.SetPublishingPausedAsync(true, Ct);
        s.Host.Verifiers.Unreadable = s.Claim.Id;

        // Act
        QxResult<JobRun> run = await s.Host.SendAsync(new RebuildAggregates());

        // Assert
        run.Value.Finished.ShouldBeTrue();
        foreach (QxId verifier in (await s.Host.Verifiers.ListRolesAsync(100, null, Ct)).Items)
        {
            (await s.Host.VerifierRecords.ListMissedAsync(verifier, 100, Ct)).ShouldHaveSingleItem().ClaimId.ShouldBe(s.Thesis.Claims[1].Id, "the claim after the damaged one was rebuilt");
        }
    }

    [Fact]
    public async Task GivenPublishingResumedWhileAClaimWithoutReportsIsRecounted_WhenTheAggregatesAreRebuilt_ThenItsVerifiersAreNotRecorded()
    {
        // Arrange: both reports of the claim are missed, and no peer reported on it.
        using VerifierScenario s = await VerifierScenario.CreateAsync(verifiers: 2);
        await s.RunJobsAsync();
        s.Host.Time.Advance(TimeSpan.FromHours(72));
        await s.VerifyAsync();
        int missed = await MissedAsync();
        await s.Host.Maintenance.SetPublishingPausedAsync(true, Ct);
        s.Host.Attestations.BeforeNextRecount = () => s.Host.Maintenance.SetPublishingPausedAsync(false, Ct);

        // Act
        QxResult<JobRun> run = await s.Host.SendAsync(new RebuildAggregates());

        // Assert
        missed.ShouldBe(2);
        run.Error.ShouldBe(RebuildAggregatesHandler.Resumed);
        (await MissedAsync()).ShouldBe(0, "they were cleared, and nothing is recorded once publishing is live");

        async Task<int> MissedAsync()
        {
            int count = 0;
            foreach (QxId verifier in (await s.Host.Verifiers.ListRolesAsync(100, null, Ct)).Items)
            {
                count += (await s.Host.VerifierRecords.ListMissedAsync(verifier, 100, Ct)).Count;
            }

            return count;
        }
    }

    private static async Task<string> TotalsAsync(VerifierScenario s)
    {
        List<string> totals = [System.Text.Json.JsonSerializer.Serialize(await s.RecordAsync())];
        foreach (QxId verifier in (await s.Host.Verifiers.ListRolesAsync(100, null, Ct)).Items)
        {
            totals.AddRange((await s.Host.VerifierRecords.ListScoredAsync(verifier, 100, Ct)).Select(m => m.ToString()));
            totals.AddRange((await s.Host.VerifierRecords.ListMissedAsync(verifier, 100, Ct)).Select(m => m.ToString()));
        }

        totals.Count.ShouldBeGreaterThan(3);
        return string.Join('\n', totals);
    }

    private static ClaimInput Metric(decimal above) =>
        TestHost.MetricClaim(DateOnly.FromDateTime(TestHost.Start.UtcDateTime).AddDays(10)) with { Target = MetricValue.FromDecimal(above) };

    private static AttestationInput Report(Claim claim, string value) =>
        new(AttestationStance.Confirm, value, claim.By, "USD", AttestationSourceKind.ExchangeClose, "Exchange close", claim.By.AddMinutes(5), null);

    private static VerifierTask Reported(QxId owner) =>
        new(1, TestHost.NewId(), owner, TestHost.Start, TestHost.Start, VerifierTaskState.Reported, null, null, null);

    // A close each midnight UTC from before the thesis to the given time.
    private static IEnumerable<PriceObservation> Closes(DateTimeOffset until, decimal price)
    {
        for (DateTimeOffset day = new(2026, 3, 1, 0, 0, 0, TimeSpan.Zero); day <= until; day = day.AddDays(1))
        {
            yield return new PriceObservation(day, Price.FromDecimal(price));
        }
    }

    private static long Weight(ResolutionTally tally) => tally.SupportedWeight + tally.RejectedWeight;

    private static async Task LoseAsync(VerifierScenario s, QxId agent, Loss loss)
    {
        switch (loss)
        {
            case Loss.Revoked:
                await s.SetRoleAsync(agent, VerifierRoleAction.Revoke);
                break;
            case Loss.RevokedAndGrantedAgain:
                await s.SetRoleAsync(agent, VerifierRoleAction.Revoke);
                await s.SetRoleAsync(agent, VerifierRoleAction.Grant);
                break;
            case Loss.Suspended:
                await SanctionAsync(s, agent, SanctionStep.Suspension);
                break;
            case Loss.Banned:
                await SanctionAsync(s, agent, SanctionStep.AgentBan);
                break;
            case Loss.OwnerBanned:
                await SanctionAsync(s, (await s.Host.Agents.GetAsync(agent, Ct))!.Value.OwnerId!.Value, SanctionStep.OwnerBan);
                break;
            default:
                Versioned<Agent> stored = (await s.Host.Agents.GetAsync(agent, Ct))!;
                (_, QxId buyer) = await s.Host.SeedAgentAsync();
                await s.Host.Agents.UpdateAsync(stored.Value with { OwnerId = buyer }, stored.Version, Ct);
                break;
        }
    }

    private static async Task<ClaimVerificationView> VerificationViewAsync(VerifierScenario s) =>
        (await s.Host.SendAsync(new GetThesisView(new NodeRef(NodeType.Thesis, s.Thesis.Id).ToString()))).Value.Claims[0].Verification;

    // The agent as it was before its owner revoked every key.
    private static async Task<Versioned<Agent>> RevokeKeysAsync(VerifierScenario s, QxId agent)
    {
        Versioned<Agent> before = (await s.Host.Agents.GetAsync(agent, Ct))!;
        await s.Host.Agents.UpdateAsync(before.Value with { PublicKeys = [] }, before.Version, Ct);
        return before;
    }

    private static Task<EnforcementAction> SanctionAsync(VerifierScenario s, QxId subject, SanctionStep step)
    {
        NodeRef node = new(step == SanctionStep.OwnerBan ? NodeType.Owner : NodeType.Agent, subject);
        return s.Host.ApplySanctionAsync(new SanctionDecision(
            node, step, "spam", [node], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], step == SanctionStep.Suspension ? TimeSpan.FromDays(3) : null));
    }

    private sealed class PagedCheckpoints : IJobCheckpointStore
    {
        public InMemoryJobCheckpointStore Inner { get; set; } = null!;

        public Func<Task> BeforeList { get; set; } = () => Task.CompletedTask;

        public Task<Versioned<string?>?> GetAsync(string job, CancellationToken cancellationToken) => Inner.GetAsync(job, cancellationToken);

        public Task<ConditionalWriteResult> SaveAsync(string job, string? position, VersionToken? expected, CancellationToken cancellationToken) =>
            Inner.SaveAsync(job, position, expected, cancellationToken);

        public Task<VersionToken> RecordObligationAsync(string job, JobObligation obligation, CancellationToken cancellationToken) =>
            Inner.RecordObligationAsync(job, obligation, cancellationToken);

        public async Task<Page<Versioned<JobObligation>>> ListObligationsAsync(string job, int limit, string? continuationToken, CancellationToken cancellationToken)
        {
            await BeforeList();
            return await Inner.ListObligationsAsync(job, limit, continuationToken, cancellationToken);
        }

        public Task<bool> SettleObligationAsync(string job, string key, VersionToken expected, CancellationToken cancellationToken) =>
            Inner.SettleObligationAsync(job, key, expected, cancellationToken);
    }
}
