// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Attestations;
using Quorix.Application.Features.Attest;
using Quorix.Application.Features.ReplayAcceptedWrite;
using Quorix.Application.Features.SubmitVerification;
using Quorix.Application.Features.VerifierRoles;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.Application.Tests.Features;

/// <summary><c>qx_attest</c>, action <c>verify</c>: one report for each task, from its verifier, in time and about the claim's window.</summary>
public sealed class SubmitVerificationTests
{
    [Fact]
    public async Task GivenAReport_WhenItIsRepeatedOrChanged_ThenTheRepeatSucceedsTheChangeIsRefusedAndOnlyTheFirstIsLogged()
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        (QxId verifier, _) = await s.AssignAsync();
        int logged = s.Host.Log.All.Count;

        // Act
        VerificationRecorded first = (await s.SubmitAsync(verifier, s.Claims.Confirming("71.25"))).Value;
        s.Host.Time.Advance(TimeSpan.FromDays(4));
        VerificationRecorded repeated = (await s.SubmitAsync(verifier, s.Claims.Confirming("71.250000"))).Value;
        QxResult<VerificationRecorded> changed = await s.SubmitAsync(verifier, s.Claims.Confirming("71.26"));

        // Assert
        first.Created.ShouldBeTrue();
        repeated.ShouldBe(first with { Created = false });
        changed.Error.ShouldNotBeNull().Message.ShouldContain("cannot be changed");
        s.Host.Log.All.Count.ShouldBe(logged + 1);
        (await s.CaseAsync()).Reports.ShouldHaveSingleItem().Report!.Value.ShouldBe(MetricValue.FromDecimal(71.25m));
    }

    [Fact]
    public async Task GivenAReportInAnotherCurrency_WhenSent_ThenItIsRefusedUnlessItIsTheOneAlreadyStored()
    {
        // Arrange: the second verifier's was stored while the instrument was quoted in euros.
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        (QxId first, QxId second) = await s.AssignAsync();
        AttestationInput euros = s.Claims.Confirming() with { Unit = "EUR" };
        await s.ReportAsync(second, s.Claims.Confirming());
        Versioned<VerifierCase> stored = (await s.Host.Verifiers.GetCaseAsync(s.Claim.Id, TestContext.Current.CancellationToken))!;
        VerifierTask task = stored.Value.Reports.Single();
        await s.Host.Verifiers.SaveCaseAsync(stored.Value.Report(task, task with { Report = task.Report! with { Unit = "EUR" } }), stored.Version, TestContext.Current.CancellationToken);

        // Act
        QxResult<VerificationRecorded> sent = await s.SubmitAsync(first, euros);
        QxResult<VerificationRecorded> repeated = await s.SubmitAsync(second, euros);

        // Assert
        sent.Error.ShouldNotBeNull().Details.ShouldHaveSingleItem().Path.ShouldBe("unit");
        repeated.Value.Created.ShouldBeFalse();
        (await s.CaseAsync()).Reports.ShouldHaveSingleItem().AgentId.ShouldBe(second);
    }

    [Fact]
    public async Task GivenAgentsWithoutTheTask_WhenTheySend_ThenEveryAnswerIsTheSameWhetherTheClaimIsBeingVerifiedOrNot()
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        await s.AssignAsync();
        (QxId other, _) = await s.VerifierAsync();
        (QxId plain, _) = await s.Host.SeedAgentAsync();

        // Act
        QxError?[] refused =
        [
            (await s.SubmitAsync(other, s.Claims.Confirming())).Error,
            (await s.SubmitAsync(plain, s.Claims.Confirming())).Error,
            (await s.SubmitAsync(s.Thesis.AgentId, s.Claims.Confirming())).Error,
            (await s.Host.SendAsync(new SubmitVerification(other, TestHost.NewId(), s.Claims.Confirming()))).Error,
        ];

        // Assert
        refused.Select(e => e!.Message).Distinct().ShouldHaveSingleItem().ShouldContain("not assigned to you");
    }

    [Theory]
    [InlineData(-1, 0, "observed_at")]
    [InlineData(1, 1, "observed_at")]
    [InlineData(0, 48, "source.retrieved_at")]
    public async Task GivenTimesOutsideTheClaimsWindowOrLaterThanNow_WhenSent_ThenTheReportIsRefusedAndNothingIsStored(int observedHours, int retrievedHours, string path)
    {
        // Arrange: the job runs 25 hours after the deadline.
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        (QxId verifier, _) = await s.AssignAsync();

        // Act
        QxResult<VerificationRecorded> refused = await s.SubmitAsync(
            verifier, s.Claims.Confirming() with { ObservedAt = s.Claim.By.AddHours(observedHours), RetrievedAt = s.Claim.By.AddHours(retrievedHours) });

        // Assert
        refused.Error.ShouldNotBeNull().Details.ShouldContain(d => d.Path == path);
        (await s.CaseAsync()).Reports.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenATimeOneTickBeforeTheClaimsDeadline_WhenSent_ThenItIsRefused()
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        (QxId verifier, _) = await s.AssignAsync();

        // Act
        QxResult<VerificationRecorded> refused = await s.SubmitAsync(verifier, s.Claims.Confirming() with { ObservedAt = s.Claim.By.AddTicks(-1) });

        // Assert
        refused.Error.ShouldNotBeNull().Details.ShouldHaveSingleItem().Path.ShouldBe("observed_at");
        (await s.CaseAsync()).Reports.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 1)]
    public async Task GivenATouchRangeOutsideTheWindow_WhenSent_ThenItIsRefused(int fromHours, int toHours)
    {
        // Arrange
        using VerifierScenario s = await TouchAsync();
        (QxId verifier, _) = await s.AssignAsync();
        AttestationInput whole = Untouched(s);

        // Act
        QxResult<VerificationRecorded> outside = await s.SubmitAsync(
            verifier, whole with { Range = whole.Range! with { From = whole.Range.From.AddHours(fromHours), To = whole.Range.To.AddHours(toHours) } });

        // Assert
        outside.Error.ShouldNotBeNull().Details.ShouldNotBeEmpty();
        (await s.CaseAsync()).Reports.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenATouchClaimNotReached_WhenBothCoverItsWholeWindow_ThenItIsRejectedAndAPartialRangeIsRefused()
    {
        // Arrange
        using VerifierScenario s = await TouchAsync();
        (QxId a, QxId b) = await s.AssignAsync();
        AttestationInput whole = Untouched(s);

        // Act: what they saw differs by more than a price's tolerance, which a touch claim does not ask about.
        QxResult<VerificationRecorded> partial = await s.SubmitAsync(a, whole with { Range = whole.Range! with { From = whole.Range.From.AddDays(1) } });
        await s.ReportAsync(a, whole);
        await s.ReportAsync(b, whole with { ObservedValue = "60", Range = whole.Range with { Low = "58" } });
        await s.VerifyAsync();

        // Assert
        partial.Error.ShouldNotBeNull().Details.ShouldContain(d => d.Path == "range");
        ClaimResolution verdict = (await s.VerdictAsync()).ShouldNotBeNull();
        (verdict.Verdict, verdict.Observed).ShouldBe((Verdict.Rejected, null));
    }

    [Fact]
    public async Task GivenAReportThatLosesARaceWithAnotherChange_WhenSent_ThenItIsReadAgainAndStored()
    {
        // Arrange: the other verifier's report lands between this one's read and its save.
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        (QxId a, QxId b) = await s.AssignAsync();
        s.Host.Verifiers.BeforeWrite = async _ =>
        {
            s.Host.Verifiers.BeforeWrite = null;
            await s.ReportAsync(b, s.Claims.Confirming());
        };

        // Act
        await s.ReportAsync(a, s.Claims.Confirming());

        // Assert: one leaf for each report, not one for each try.
        VerifierCase stored = await s.CaseAsync();
        stored.Reports.Select(t => t.AgentId).ShouldBe([a, b], ignoreOrder: true);
        Leaves(s).ShouldBe([Hash(stored, a), Hash(stored, b)], ignoreOrder: true);
    }

    [Theory]
    [InlineData("71.25", true)]
    [InlineData("71.26", false)]
    public async Task GivenTwoRequestsOfOneVerifierAtOnce_WhenTheSecondIsSaved_ThenOnlyAnEqualReportSucceedsAndTheLoserIsNeverLogged(string first, bool equal)
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        (QxId verifier, _) = await s.AssignAsync();
        s.Host.Verifiers.BeforeWrite = async _ =>
        {
            s.Host.Verifiers.BeforeWrite = null;
            await s.ReportAsync(verifier, s.Claims.Confirming(first));
        };

        // Act
        QxResult<VerificationRecorded> second = await s.SubmitAsync(verifier, s.Claims.Confirming("71.25"));
        List<ReplayOutcome> replayed = await ReplayAllAsync(s);

        // Assert
        second.IsSuccess.ShouldBe(equal);
        (second.IsSuccess && second.Value.Created).ShouldBeFalse();
        replayed.ShouldBe([ReplayOutcome.Completed, ReplayOutcome.Discarded], ignoreOrder: true);
        Leaves(s).ShouldBe([Hash(await s.CaseAsync(), verifier)]);
    }

    [Fact]
    public async Task GivenAVerifierRevokedWhileItsReportIsSaved_WhenRefused_ThenItIsNeitherStoredNorLogged()
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        (QxId verifier, _) = await s.AssignAsync();
        s.Host.Verifiers.BeforeWrite = async _ =>
        {
            s.Host.Verifiers.BeforeWrite = null;
            await s.SetRoleAsync(verifier, VerifierRoleAction.Revoke);
            await s.VerifyAsync();
        };

        // Act
        QxResult<VerificationRecorded> refused = await s.SubmitAsync(verifier, s.Claims.Confirming());
        List<ReplayOutcome> replayed = await ReplayAllAsync(s);

        // Assert
        refused.Error.ShouldNotBeNull().Message.ShouldContain("not assigned to you");
        replayed.ShouldBe([ReplayOutcome.Discarded]);
        (await s.CaseAsync()).ReportedTaskOf(verifier).ShouldBeNull();
        Leaves(s).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenBothReportsStoredAndNeitherLogged_WhenReplayedAfterTheClaimWasVerifiedAndSettled_ThenEachVerifierHasItsOwnLeaf()
    {
        // Arrange: the log fails after each report is stored; the verification moves on without the leaves.
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        (QxId a, QxId b) = await s.AssignAsync();
        foreach (QxId verifier in new[] { a, b })
        {
            s.Host.Log.FailNext = 1;
            await Should.ThrowAsync<InvalidOperationException>(() => s.SubmitAsync(verifier, s.Claims.Confirming()));
        }

        await s.VerifyAsync();
        (await s.VerdictAsync()).ShouldNotBeNull();
        await s.Claims.ResolveAsync(Verdict.Supported, 71.25m);
        Leaves(s).ShouldBeEmpty();

        // Act
        List<ReplayOutcome> replayed = await ReplayAllAsync(s);

        // Assert
        VerifierCase stored = await s.CaseAsync();
        replayed.ShouldBe([ReplayOutcome.Completed, ReplayOutcome.Completed]);
        Leaves(s).ShouldBe([Hash(stored, a), Hash(stored, b)]);
    }

    private static List<ContentHash> Leaves(VerifierScenario s) => [.. s.Host.Log.All.Where(e => e.Node == s.Claims.ClaimNode).Select(e => e.Hash)];

    private static ContentHash Hash(VerifierCase stored, QxId verifier) => AttestationEntries.StoredHash(stored, verifier).ShouldNotBeNull();

    // Every message of the claim, once nothing can still land.
    private static async Task<List<ReplayOutcome>> ReplayAllAsync(VerifierScenario s)
    {
        s.Host.Time.Advance(ReplayAcceptedWriteHandler.AbandonAfter);
        List<ReplayOutcome> outcomes = [];
        foreach ((AcceptedWrite message, _) in s.Host.Accepted.Enqueued.Where(e => e.Message.Node == s.Claims.ClaimNode))
        {
            outcomes.Add((await s.Host.SendAsync(new ReplayAcceptedWrite(message))).Value);
        }

        return outcomes;
    }

    [Fact]
    public async Task GivenAVerifierRevoked_WhenItSends_ThenItIsRefusedAtOnce()
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        (QxId verifier, _) = await s.AssignAsync();
        await s.SetRoleAsync(verifier, VerifierRoleAction.Revoke);

        // Act and assert
        (await s.SubmitAsync(verifier, s.Claims.Confirming())).Error.ShouldNotBeNull().Message.ShouldContain("not assigned to you");
    }

    private static Task<VerifierScenario> TouchAsync() => VerifierScenario.CreateAsync(claims:
    [
        TestHost.MetricClaim(DateOnly.FromDateTime(TestHost.Start.UtcDateTime).AddDays(10)) with { Test = ClaimTest.Touch },
    ]);

    // Never above 70 from publication to the deadline.
    private static AttestationInput Untouched(VerifierScenario s) =>
        s.Claims.Disputing("65") with { Range = new AttestationRangeInput("69", "64", s.Thesis.PublishedAt, s.Claim.By) };
}
