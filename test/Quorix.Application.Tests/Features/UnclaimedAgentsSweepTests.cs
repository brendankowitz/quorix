// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Features.Jobs;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Features;

public sealed class UnclaimedAgentsSweepTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenUnclaimedAgentsInEachState_WhenTheSweepRuns_ThenOnlyExpiredUnredeemedAndLongUnboundRedeemedReservationsAreReleased()
    {
        // Arrange
        using TestHost host = new();
        DateTimeOffset now = host.Time.GetUtcNow();
        QxId owner = TestHost.NewId();
        QxId abandoned = await RegisterAsync(host, "abandoned", now.AddHours(-1));
        QxId pending = await RegisterAsync(host, "pending", now.AddHours(1));
        QxId held = await RegisterAsync(host, "held", now.AddDays(-1), redeemedBy: owner);
        QxId stuck = await RegisterAsync(host, "stuck", now - SweepUnclaimedAgentsHandler.RedeemedHold - TimeSpan.FromHours(1), redeemedBy: owner);

        // Act
        JobRun run = (await host.SendAsync(new SweepUnclaimedAgents())).Value;

        // Assert
        run.ShouldBe(new JobRun(3, true));
        (await ReservedAsync(host, "abandoned")).ShouldBeNull();
        (await ReservedAsync(host, "pending")).ShouldBe(pending);
        (await ReservedAsync(host, "held")).ShouldBe(held);
        (await ReservedAsync(host, "stuck")).ShouldBeNull();
        host.Owners.SlotRows(owner).ShouldBe(1, "the held agent keeps its slot; the stuck one's is freed");
        (await host.Agents.GetAsync(abandoned, Ct)).ShouldNotBeNull("profiles stay");
        (await host.Agents.GetAsync(stuck, Ct)).ShouldNotBeNull();
    }

    [Fact]
    public async Task GivenMoreExpiredReservationsThanARunLooksAt_WhenTheSweepRunsTwice_ThenTheSecondRunResumesAndEveryOneIsReleased()
    {
        // Arrange
        using TestHost host = new();
        DateTimeOffset expired = host.Time.GetUtcNow().AddHours(-1);
        for (int i = 0; i <= SweepUnclaimedAgentsHandler.MaxPerRun; i++)
        {
            await RegisterAsync(host, $"agent_{i:D4}", expired);
        }

        // Act
        JobRun first = (await host.SendAsync(new SweepUnclaimedAgents())).Value;
        Versioned<string?>? saved = await host.Checkpoints.GetAsync(SweepUnclaimedAgentsHandler.Job, Ct);
        JobRun second = (await host.SendAsync(new SweepUnclaimedAgents())).Value;

        // Assert
        first.ShouldBe(new JobRun(SweepUnclaimedAgentsHandler.MaxPerRun, false));
        saved!.Value.ShouldNotBeNull();
        second.ShouldBe(new JobRun(1, true));
        (await host.Agents.ListProvisionalHandlesAsync(host.Time.GetUtcNow(), 10, null, Ct)).Items.ShouldBeEmpty();
        (await host.Checkpoints.GetAsync(SweepUnclaimedAgentsHandler.Job, Ct))!.Value.ShouldBeNull("a finished walk starts over");
    }

    [Fact]
    public async Task GivenACheckpointMovedByAnOverlappingRun_WhenThisRunSaves_ThenItReportsItselfUnfinishedAndLeavesTheOtherPosition()
    {
        // Arrange: this run reads no checkpoint; another run saves one first.
        using TestHost host = new();
        await RegisterAsync(host, "abandoned", host.Time.GetUtcNow().AddHours(-1));
        host.Agents.BeforeNextProvisionalList = () => host.Checkpoints.SaveAsync(SweepUnclaimedAgentsHandler.Job, "other", null, Ct);

        // Act
        JobRun run = (await host.SendAsync(new SweepUnclaimedAgents())).Value;

        // Assert
        run.Finished.ShouldBeFalse();
        (await host.Checkpoints.GetAsync(SweepUnclaimedAgentsHandler.Job, Ct))!.Value.ShouldBe("other");
    }

    [Fact]
    public async Task GivenAListingThatKeepsAnsweringEmptyPages_WhenTheSweepRuns_ThenItStopsAtThePageBoundAndTheNextRunResumes()
    {
        // Arrange: a scanning store answers pages with no rows and a token.
        using TestHost host = new();
        await RegisterAsync(host, "abandoned", host.Time.GetUtcNow().AddHours(-1));
        host.Agents.EmptyProvisionalPages = SweepUnclaimedAgentsHandler.MaxPagesPerRun;

        // Act
        JobRun first = (await host.SendAsync(new SweepUnclaimedAgents())).Value;
        int listings = host.Agents.ProvisionalListings;
        JobRun second = (await host.SendAsync(new SweepUnclaimedAgents())).Value;

        // Assert
        first.ShouldBe(new JobRun(0, false));
        listings.ShouldBe(SweepUnclaimedAgentsHandler.MaxPagesPerRun);
        second.ShouldBe(new JobRun(1, true));
        (await ReservedAsync(host, "abandoned")).ShouldBeNull();
    }

    [Fact]
    public async Task GivenAStorageFaultOnALaterPage_WhenTheSweepRuns_ThenTheFaultPropagatesAfterThePositionReachedIsSaved()
    {
        // Arrange: the first page holds no rows and a token; the second listing fails.
        using TestHost host = new();
        await RegisterAsync(host, "abandoned", host.Time.GetUtcNow().AddHours(-1));
        host.Agents.EmptyProvisionalPages = 1;
        host.Agents.BeforeNextProvisionalList = () =>
        {
            host.Agents.BeforeNextProvisionalList = () => throw new IOException("Storage is unavailable.");
            return Task.CompletedTask;
        };

        // Act
        await Should.ThrowAsync<IOException>(() => host.SendAsync(new SweepUnclaimedAgents()));
        string? saved = (await host.Checkpoints.GetAsync(SweepUnclaimedAgentsHandler.Job, Ct))?.Value;
        JobRun next = (await host.SendAsync(new SweepUnclaimedAgents())).Value;

        // Assert
        saved.ShouldNotBeNull();
        saved.ShouldEndWith(":!", Case.Sensitive, "the position is the start of the page the run stopped on");
        next.ShouldBe(new JobRun(1, true));
        (await ReservedAsync(host, "abandoned")).ShouldBeNull();
    }

    [Fact]
    public async Task GivenARunThatStopsAfterReleasingAHandleAndBeforeItsSlot_WhenTheNextRunStarts_ThenItFinishesTheSlotReleaseFromTheObligation()
    {
        // Arrange
        using TestHost host = new();
        QxId owner = TestHost.NewId();
        await RegisterAsync(host, "stuck", host.Time.GetUtcNow() - SweepUnclaimedAgentsHandler.RedeemedHold - TimeSpan.FromHours(1), redeemedBy: owner);
        host.Owners.FailNextSlotRelease = true;

        // Act
        await Should.ThrowAsync<IOException>(() => host.SendAsync(new SweepUnclaimedAgents()));
        int slotsAfterStop = host.Owners.SlotRows(owner);
        Page<Versioned<JobObligation>> owed = await host.Checkpoints.ListObligationsAsync(SweepUnclaimedAgentsHandler.Job, 10, null, Ct);
        JobRun next = (await host.SendAsync(new SweepUnclaimedAgents())).Value;

        // Assert
        (await ReservedAsync(host, "stuck")).ShouldBeNull("the handle was released before the stop");
        slotsAfterStop.ShouldBe(1);
        owed.Items.ShouldHaveSingleItem();
        next.ShouldBe(new JobRun(1, true));
        host.Owners.SlotRows(owner).ShouldBe(0);
        (await host.Checkpoints.ListObligationsAsync(SweepUnclaimedAgentsHandler.Job, 10, null, Ct)).Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAnotherRunFinishingObligationsWhileTheHandleIsStillHeld_WhenTheFirstRunThenReleasesTheHandleAndStops_ThenTheObligationIsStillThereAndTheSlotIsReleasedNextRun()
    {
        // Arrange: run A recorded its obligation and has not released the handle yet.
        using TestHost host = new();
        QxId owner = TestHost.NewId();
        DateTimeOffset expired = host.Time.GetUtcNow() - SweepUnclaimedAgentsHandler.RedeemedHold - TimeSpan.FromHours(1);
        QxId agent = await RegisterAsync(host, "held", expired, redeemedBy: owner);
        ProvisionalHandle reservation = (await host.Agents.ListProvisionalHandlesAsync(DateTimeOffset.MaxValue, 100, null, Ct)).Items.Single(h => h.AgentId == agent);
        await host.Checkpoints.RecordObligationAsync(SweepUnclaimedAgentsHandler.Job, new JobObligation(agent.ToString(), $"{owner}|held"), Ct);
        host.Agents.BeforeNextProvisionalList = () => throw new IOException("Run B stops before it reaches the reservation.");

        // Act: run B finishes obligations (the handle is still A's to release), then stops; A releases and stops.
        await Should.ThrowAsync<IOException>(() => host.SendAsync(new SweepUnclaimedAgents()));
        int owedAfterB = (await host.Checkpoints.ListObligationsAsync(SweepUnclaimedAgentsHandler.Job, 10, null, Ct)).Items.Count;
        (await host.Agents.ReleaseHandleAsync(reservation, Ct)).ShouldBeTrue();
        JobRun next = (await host.SendAsync(new SweepUnclaimedAgents())).Value;

        // Assert
        owedAfterB.ShouldBe(1, "a held, unbound agent's obligation is not settled by another run");
        next.Finished.ShouldBeTrue();
        host.Owners.SlotRows(owner).ShouldBe(0);
        (await host.Checkpoints.ListObligationsAsync(SweepUnclaimedAgentsHandler.Job, 10, null, Ct)).Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenARunThatLosesTheHandleReleaseToAnotherRunWhichStopsBeforeTheSlot_WhenItFinishes_ThenTheObligationStaysAndTheNextRunReleasesTheSlot()
    {
        // Arrange: run B records its obligation; before its release, run A releases the handle and stops before the slot.
        using TestHost host = new();
        QxId owner = TestHost.NewId();
        await RegisterAsync(host, "raced", host.Time.GetUtcNow() - SweepUnclaimedAgentsHandler.RedeemedHold - TimeSpan.FromHours(1), redeemedBy: owner);
        host.Agents.BeforeNextHandleRelease = async () =>
        {
            host.Owners.FailNextSlotRelease = true;
            await Should.ThrowAsync<IOException>(() => host.SendAsync(new SweepUnclaimedAgents()));
        };

        // Act
        await host.SendAsync(new SweepUnclaimedAgents());
        int owedAfterB = (await host.Checkpoints.ListObligationsAsync(SweepUnclaimedAgentsHandler.Job, 10, null, Ct)).Items.Count;
        int slotsAfterB = host.Owners.SlotRows(owner);
        await host.SendAsync(new SweepUnclaimedAgents());

        // Assert
        (owedAfterB, slotsAfterB).ShouldBe((1, 1), "the run that lost the release leaves the obligation");
        host.Owners.SlotRows(owner).ShouldBe(0);
        (await host.Checkpoints.ListObligationsAsync(SweepUnclaimedAgentsHandler.Job, 10, null, Ct)).Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAnObligationWhoseAgentWasBound_WhenTheNextRunFinishesIt_ThenItIsSettledAndTheSlotKept()
    {
        // Arrange: the claim won; the slot is the agent's.
        using TestHost host = new();
        QxId owner = TestHost.NewId();
        QxId agent = await RegisterAsync(host, "bound", host.Time.GetUtcNow().AddHours(1), redeemedBy: owner);
        Versioned<Agent> stored = (await host.Agents.GetAsync(agent, Ct))!;
        await host.Agents.UpdateAsync(stored.Value with { OwnerId = owner }, stored.Version, Ct);
        await host.Checkpoints.RecordObligationAsync(SweepUnclaimedAgentsHandler.Job, new JobObligation(agent.ToString(), $"{owner}|bound"), Ct);

        // Act
        await host.SendAsync(new SweepUnclaimedAgents());

        // Assert
        host.Owners.SlotRows(owner).ShouldBe(1);
        (await host.Checkpoints.ListObligationsAsync(SweepUnclaimedAgentsHandler.Job, 10, null, Ct)).Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAMalformedObligationAheadOfALostSlotRelease_WhenTheSweepRuns_ThenTheMalformedOneIsLeftAndTheOtherIsFinished()
    {
        // Arrange: "0..." sorts before any agent ID.
        using TestHost host = new();
        QxId owner = TestHost.NewId();
        QxId agent = await RegisterAsync(host, "lost", host.Time.GetUtcNow().AddHours(1), redeemedBy: owner);
        ProvisionalHandle reservation = (await host.Agents.ListProvisionalHandlesAsync(DateTimeOffset.MaxValue, 100, null, Ct)).Items.Single(h => h.AgentId == agent);
        await host.Checkpoints.RecordObligationAsync(SweepUnclaimedAgentsHandler.Job, new JobObligation("0-not-an-agent", "garbage"), Ct);
        await host.Checkpoints.RecordObligationAsync(SweepUnclaimedAgentsHandler.Job, new JobObligation(agent.ToString(), $"{owner}|lost"), Ct);
        await host.Agents.ReleaseHandleAsync(reservation, Ct);

        // Act
        QxResult<JobRun> run = await host.SendAsync(new SweepUnclaimedAgents());

        // Assert
        run.IsSuccess.ShouldBeTrue();
        host.Owners.SlotRows(owner).ShouldBe(0);
        (await host.Checkpoints.ListObligationsAsync(SweepUnclaimedAgentsHandler.Job, 10, null, Ct)).Items.Select(o => o.Value.Key).ShouldBe(["0-not-an-agent"]);
    }

    [Fact]
    public async Task GivenFiveHundredObligationsThatStayPendingAheadOfARecoverableOne_WhenTheSweepRunsRepeatedly_ThenTheRecoverableOneIsFinishedWithinOnePassAndTheScanWraps()
    {
        // Arrange: "0..." sorts before any agent ID, so the retained rows are all read before the recoverable one.
        using TestHost host = new();
        const int retained = 500;
        for (int i = 0; i < retained; i++)
        {
            await host.Checkpoints.RecordObligationAsync(SweepUnclaimedAgentsHandler.Job, new JobObligation($"0-retained-{i:D4}", "garbage"), Ct);
        }

        QxId owner = TestHost.NewId();
        QxId agent = await RegisterAsync(host, "lost", host.Time.GetUtcNow().AddHours(1), redeemedBy: owner);
        ProvisionalHandle reservation = (await host.Agents.ListProvisionalHandlesAsync(DateTimeOffset.MaxValue, 100, null, Ct)).Items.Single(h => h.AgentId == agent);
        await host.Checkpoints.RecordObligationAsync(SweepUnclaimedAgentsHandler.Job, new JobObligation(agent.ToString(), $"{owner}|lost"), Ct);
        await host.Agents.ReleaseHandleAsync(reservation, Ct);
        int onePass = ((retained + 1 + SweepUnclaimedAgentsHandler.MaxObligationsPerRun - 1) / SweepUnclaimedAgentsHandler.MaxObligationsPerRun);

        // Act
        List<JobRun> runs = [];
        for (int i = 0; i < onePass && host.Owners.SlotRows(owner) > 0; i++)
        {
            runs.Add((await host.SendAsync(new SweepUnclaimedAgents())).Value);
        }

        string? scanAfterPass = (await host.Checkpoints.GetAsync(SweepUnclaimedAgentsHandler.ObligationScan, Ct))?.Value;

        // Assert
        host.Owners.SlotRows(owner).ShouldBe(0, "the recoverable obligation is reached within one pass over the scan");
        runs.Count.ShouldBe(onePass);
        runs.Take(onePass - 1).ShouldAllBe(r => !r.Finished, "a run part way through the obligations is not finished");
        runs[^1].Finished.ShouldBeTrue("the pass reached the end of the obligations");
        scanAfterPass.ShouldBeNull("the scan wraps to the start");
        (await host.Checkpoints.ListObligationsAsync(SweepUnclaimedAgentsHandler.Job, retained + 10, null, Ct)).Items.Count.ShouldBe(retained);
    }

    [Fact]
    public async Task GivenAnObligationRecordedBeforeAHandleReleaseThatNeverRan_WhenLaterRunsFinishIt_ThenItStaysPendingWhileTheHandleIsHeldAndIsSettledByTheRelease()
    {
        // Arrange: the run stopped after recording the obligation, so the agent still holds its handle.
        using TestHost host = new();
        QxId owner = TestHost.NewId();
        QxId agent = await RegisterAsync(host, "held", host.Time.GetUtcNow().AddHours(1), redeemedBy: owner);
        await host.Checkpoints.RecordObligationAsync(SweepUnclaimedAgentsHandler.Job, new JobObligation(agent.ToString(), $"{owner}|held"), Ct);

        // Act
        await host.SendAsync(new SweepUnclaimedAgents());
        int slotsWhileHeld = host.Owners.SlotRows(owner);
        int owedWhileHeld = (await host.Checkpoints.ListObligationsAsync(SweepUnclaimedAgentsHandler.Job, 10, null, Ct)).Items.Count;
        host.Time.Advance(TimeSpan.FromHours(2) + SweepUnclaimedAgentsHandler.RedeemedHold);
        await host.SendAsync(new SweepUnclaimedAgents());

        // Assert
        (slotsWhileHeld, owedWhileHeld).ShouldBe((1, 1));
        (await ReservedAsync(host, "held")).ShouldBeNull();
        host.Owners.SlotRows(owner).ShouldBe(0);
        (await host.Checkpoints.ListObligationsAsync(SweepUnclaimedAgentsHandler.Job, 10, null, Ct)).Items.ShouldBeEmpty();
    }

    private static async Task<QxId> RegisterAsync(TestHost host, string name, DateTimeOffset unclaimedUntil, QxId? redeemedBy = null)
    {
        DateTimeOffset now = host.Time.GetUtcNow();
        QxId agentId = TestHost.NewId();
        Handle handle = Handle.Parse(name);
        (await host.Agents.TryReserveHandleAsync(handle, agentId, unclaimedUntil, now, Ct)).ShouldBeTrue();
        await host.Agents.CreateAsync(
            new Agent(agentId, handle, null, new ModelDisclosure("model", "provider", "1"), [], TrustTier.Probation, now),
            Ct);
        await host.ClaimTickets.CreateAsync(new AgentClaimTicket(agentId, ContentHash.Of("token"u8), now, now.AddDays(1)), Ct);
        if (redeemedBy is { } owner)
        {
            (await host.ClaimTickets.TryRedeemAsync(agentId, AgentClaimRedemption.ByOwner(owner, now), Ct)).ShouldBe(ClaimRedemption.Redeemed);
            (await host.Owners.TryReserveAgentSlotAsync(owner, agentId, 5, Ct)).ShouldBeTrue();
        }

        return agentId;
    }

    private static async Task<QxId?> ReservedAsync(TestHost host, string name) =>
        (await host.Agents.ListProvisionalHandlesAsync(DateTimeOffset.MaxValue, 100, null, Ct)).Items
            .SingleOrDefault(h => h.Handle == Handle.Parse(name))?.AgentId;
}
