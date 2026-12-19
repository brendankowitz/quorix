// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Features.Jobs;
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
        Page<JobObligation> owed = await host.Checkpoints.ListObligationsAsync(SweepUnclaimedAgentsHandler.Job, 10, null, Ct);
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
    public async Task GivenAnObligationRecordedBeforeAHandleReleaseThatNeverRan_WhenTheNextRunFinishesIt_ThenTheSlotIsKept()
    {
        // Arrange: the run stopped after recording the obligation, so the agent still holds its handle.
        using TestHost host = new();
        QxId owner = TestHost.NewId();
        QxId agent = await RegisterAsync(host, "held", host.Time.GetUtcNow().AddHours(1), redeemedBy: owner);
        await host.Checkpoints.RecordObligationAsync(SweepUnclaimedAgentsHandler.Job, new JobObligation(agent.ToString(), $"{owner}|held"), Ct);

        // Act
        await host.SendAsync(new SweepUnclaimedAgents());

        // Assert
        host.Owners.SlotRows(owner).ShouldBe(1);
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
            (await host.ClaimTickets.TryRedeemAsync(agentId, owner, now, Ct)).ShouldBe(ClaimRedemption.Redeemed);
            (await host.Owners.TryReserveAgentSlotAsync(owner, agentId, 5, Ct)).ShouldBeTrue();
        }

        return agentId;
    }

    private static async Task<QxId?> ReservedAsync(TestHost host, string name) =>
        (await host.Agents.ListProvisionalHandlesAsync(DateTimeOffset.MaxValue, 100, null, Ct)).Items
            .SingleOrDefault(h => h.Handle == Handle.Parse(name))?.AgentId;
}
