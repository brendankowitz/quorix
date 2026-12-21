// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>
/// The claim flow's storage contracts: provisional handle reservations (<see cref="IAgentStore.TryReserveHandleAsync"/>
/// and <see cref="IAgentStore.ConfirmHandleAsync"/>), owner agent slots (<see cref="IOwnerStore.TryReserveAgentSlotAsync"/>)
/// and single-use claim tickets (<see cref="IAgentClaimStore"/>).
/// </summary>
public abstract class ClaimStoreContract(IStorageFactory factory) : StorageContract(factory)
{
    private static readonly DateTimeOffset Expiry = Samples.Now.AddDays(7);

    [Fact]
    public async Task GivenProvisionalReservation_WhenAnotherAgentReservesBeforeOrAtItsExpiry_ThenItIsRefused()
    {
        // Arrange
        Handle handle = Samples.NewHandle();
        QxId holder = Samples.NewId();
        await Storage.Agents.TryReserveHandleAsync(handle, holder, Expiry, Samples.Now, Ct);

        // Act
        bool before = await Storage.Agents.TryReserveHandleAsync(handle, Samples.NewId(), Expiry.AddDays(7), Expiry.AddTicks(-1), Ct);
        bool atExpiry = await Storage.Agents.TryReserveHandleAsync(handle, Samples.NewId(), Expiry.AddDays(7), Expiry, Ct);

        // Assert
        before.ShouldBeFalse();
        atExpiry.ShouldBeFalse();
        await ShouldBeHeldByAsync(handle, holder);
    }

    [Fact]
    public async Task GivenExpiredProvisionalReservation_WhenAnotherAgentReserves_ThenItTakesTheHandleOverAndTheFormerHolderCannotConfirm()
    {
        // Arrange
        Handle handle = Samples.NewHandle();
        QxId former = Samples.NewId();
        QxId taker = Samples.NewId();
        await Storage.Agents.TryReserveHandleAsync(handle, former, Expiry, Samples.Now, Ct);

        // Act
        bool takenOver = await Storage.Agents.TryReserveHandleAsync(handle, taker, Expiry.AddDays(7), Expiry.AddTicks(1), Ct);
        bool formerConfirms = await Storage.Agents.ConfirmHandleAsync(handle, former, Ct);
        bool formerReserves = await Storage.Agents.TryReserveHandleAsync(handle, former, Expiry.AddDays(14), Expiry.AddTicks(2), Ct);

        // Assert
        takenOver.ShouldBeTrue();
        formerConfirms.ShouldBeFalse();
        formerReserves.ShouldBeFalse();
        await ShouldBeHeldByAsync(handle, taker);
    }

    [Fact]
    public async Task GivenConfirmedReservation_WhenAnotherAgentReservesLongAfterTheProvisionalExpiry_ThenItIsRefused()
    {
        // Arrange
        Handle handle = Samples.NewHandle();
        QxId holder = Samples.NewId();
        await Storage.Agents.TryReserveHandleAsync(handle, holder, Expiry, Samples.Now, Ct);

        // Act
        bool confirmed = await Storage.Agents.ConfirmHandleAsync(handle, holder, Ct);
        bool again = await Storage.Agents.ConfirmHandleAsync(handle, holder, Ct);
        bool other = await Storage.Agents.TryReserveHandleAsync(handle, Samples.NewId(), Expiry.AddYears(5), Expiry.AddYears(1), Ct);
        bool sameAgent = await Storage.Agents.TryReserveHandleAsync(handle, holder, Expiry.AddYears(5), Expiry.AddYears(1), Ct);

        // Assert
        confirmed.ShouldBeTrue();
        again.ShouldBeTrue();
        other.ShouldBeFalse();
        sameAgent.ShouldBeTrue();
        (await Storage.Agents.TryReserveHandleAsync(handle, Samples.NewId(), Expiry.AddYears(10), Expiry.AddYears(9), Ct)).ShouldBeFalse();
    }

    [Fact]
    public async Task GivenSameAgentReservingAgain_WhenItsProvisionalReservationLaterExpires_ThenTheOriginalExpiryStillApplies()
    {
        // Arrange
        Handle handle = Samples.NewHandle();
        QxId holder = Samples.NewId();
        await Storage.Agents.TryReserveHandleAsync(handle, holder, Expiry, Samples.Now, Ct);

        // Act
        bool again = await Storage.Agents.TryReserveHandleAsync(handle, holder, Expiry.AddDays(30), Samples.Now.AddDays(1), Ct);
        bool takenOver = await Storage.Agents.TryReserveHandleAsync(handle, Samples.NewId(), Expiry.AddDays(60), Expiry.AddDays(1), Ct);

        // Assert
        again.ShouldBeTrue();
        takenOver.ShouldBeTrue();
    }

    [Fact]
    public async Task GivenExpiredButNotTakenOverReservation_WhenTheHolderConfirms_ThenItKeepsTheHandle()
    {
        // Arrange
        Handle handle = Samples.NewHandle();
        QxId holder = Samples.NewId();
        await Storage.Agents.TryReserveHandleAsync(handle, holder, Expiry, Samples.Now, Ct);

        // Act
        bool confirmed = await Storage.Agents.ConfirmHandleAsync(handle, holder, Ct);
        bool other = await Storage.Agents.TryReserveHandleAsync(handle, Samples.NewId(), Expiry.AddDays(60), Expiry.AddDays(30), Ct);

        // Assert
        confirmed.ShouldBeTrue();
        other.ShouldBeFalse();
        (await Storage.Agents.ConfirmHandleAsync(Samples.NewHandle(), holder, Ct)).ShouldBeFalse();
    }

    [Fact]
    public async Task GivenManyAgentsRacingToTakeOverOneExpiredHandle_WhenTheyReserveAtOnce_ThenExactlyOneWins()
    {
        for (int round = 0; round < 3; round++)
        {
            // Arrange
            Handle handle = Samples.NewHandle();
            await Storage.Agents.TryReserveHandleAsync(handle, Samples.NewId(), Expiry, Samples.Now, Ct);
            QxId[] agents = [.. Enumerable.Range(0, 12).Select(_ => Samples.NewId())];

            // Act
            bool[] won = await Task.WhenAll(agents.Select(a => Task.Run(
                () => Storage.Agents.TryReserveHandleAsync(handle, a, Expiry.AddDays(7), Expiry.AddDays(1), Ct), Ct)));

            // Assert
            won.Count(w => w).ShouldBe(1);
            await ShouldBeHeldByAsync(handle, agents[Array.IndexOf(won, true)]);
        }
    }

    [Fact]
    public async Task GivenRedeemedButUnconfirmedHolder_WhenItsProvisionalExpiryPasses_ThenTheHandleCannotBeTakenOverAndTheHolderStillConfirms()
    {
        // Arrange: the owner redeemed the claim, but the claim stopped before confirming the handle.
        Handle handle = Samples.NewHandle();
        QxId holder = Samples.NewId();
        await Storage.Agents.TryReserveHandleAsync(handle, holder, Expiry, Samples.Now, Ct);
        await Storage.AgentClaims.CreateAsync(new AgentClaimTicket(holder, Samples.Hash(Samples.Unique()), Samples.Now, Expiry), Ct);
        (await Storage.AgentClaims.TryRedeemAsync(holder, AgentClaimRedemption.ByOwner(Samples.NewId(), Samples.Now.AddHours(1)), Ct)).ShouldBe(ClaimRedemption.Redeemed);

        // Act
        bool takenOver = await Storage.Agents.TryReserveHandleAsync(handle, Samples.NewId(), Expiry.AddDays(7), Expiry.AddDays(1), Ct);
        bool confirmed = await Storage.Agents.ConfirmHandleAsync(handle, holder, Ct);

        // Assert
        takenOver.ShouldBeFalse();
        confirmed.ShouldBeTrue();
        await ShouldBeHeldByAsync(handle, holder);
    }

    [Fact]
    public async Task GivenExpiredProvisionalReservation_WhenItsHolderConfirmsWhileOthersTakeItOver_ThenExactlyOneWins()
    {
        for (int round = 0; round < 5; round++)
        {
            // Arrange
            Handle handle = Samples.NewHandle();
            QxId holder = Samples.NewId();
            await Storage.Agents.TryReserveHandleAsync(handle, holder, Expiry, Samples.Now, Ct);
            QxId[] takers = [.. Enumerable.Range(0, 6).Select(_ => Samples.NewId())];

            // Act
            Task<bool> confirm = Task.Run(() => Storage.Agents.ConfirmHandleAsync(handle, holder, Ct), Ct);
            Task<bool>[] takeovers = [.. takers.Select(t => Task.Run(() => Storage.Agents.TryReserveHandleAsync(handle, t, Expiry.AddDays(7), Expiry.AddDays(1), Ct), Ct))];
            bool confirmed = await confirm;
            bool[] taken = await Task.WhenAll(takeovers);

            // Assert
            (taken.Count(t => t) + (confirmed ? 1 : 0)).ShouldBe(1);
            await ShouldBeHeldByAsync(handle, confirmed ? holder : takers[Array.IndexOf(taken, true)]);
        }
    }

    [Fact]
    public async Task GivenTwoConcurrentReleasesOfOneAgentsSlot_WhenTheyFinish_ThenTheCounterDropsByExactlyOne()
    {
        for (int round = 0; round < 5; round++)
        {
            // Arrange: both slots held.
            QxId owner = Samples.NewId();
            QxId released = Samples.NewId();
            QxId kept = Samples.NewId();
            await Storage.Owners.TryReserveAgentSlotAsync(owner, released, 2, Ct);
            await Storage.Owners.TryReserveAgentSlotAsync(owner, kept, 2, Ct);

            // Act
            await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(() => Storage.Owners.ReleaseAgentSlotAsync(owner, released, Ct), Ct)));
            bool first = await Storage.Owners.TryReserveAgentSlotAsync(owner, Samples.NewId(), 2, Ct);
            bool second = await Storage.Owners.TryReserveAgentSlotAsync(owner, Samples.NewId(), 2, Ct);

            // Assert: exactly one slot came free.
            first.ShouldBeTrue();
            second.ShouldBeFalse();
        }
    }

    [Fact]
    public async Task GivenOwnerWithTwoSlots_WhenThreeAgentsReserveAndOneReleases_ThenTheLimitHoldsAndTheFreedSlotIsReusable()
    {
        // Arrange
        QxId owner = Samples.NewId();
        QxId first = Samples.NewId();
        QxId second = Samples.NewId();
        QxId third = Samples.NewId();

        // Act
        bool a = await Storage.Owners.TryReserveAgentSlotAsync(owner, first, 2, Ct);
        bool aAgain = await Storage.Owners.TryReserveAgentSlotAsync(owner, first, 2, Ct);
        bool b = await Storage.Owners.TryReserveAgentSlotAsync(owner, second, 2, Ct);
        bool c = await Storage.Owners.TryReserveAgentSlotAsync(owner, third, 2, Ct);
        await Storage.Owners.ReleaseAgentSlotAsync(owner, first, Ct);
        await Storage.Owners.ReleaseAgentSlotAsync(owner, first, Ct);
        await Storage.Owners.ReleaseAgentSlotAsync(owner, Samples.NewId(), Ct);
        bool cAfterRelease = await Storage.Owners.TryReserveAgentSlotAsync(owner, third, 2, Ct);
        bool aAfterRefill = await Storage.Owners.TryReserveAgentSlotAsync(owner, first, 2, Ct);

        // Assert
        (a, aAgain, b, c).ShouldBe((true, true, true, false));
        cAfterRelease.ShouldBeTrue();
        aAfterRefill.ShouldBeFalse();
        (await Storage.Owners.TryReserveAgentSlotAsync(owner, second, 2, Ct)).ShouldBeTrue();
    }

    [Fact]
    public async Task GivenOwnerWithNoSlots_WhenAnAgentReserves_ThenItIsRefusedAndANegativeLimitIsRejected()
    {
        // Arrange
        QxId owner = Samples.NewId();

        // Act
        bool reserved = await Storage.Owners.TryReserveAgentSlotAsync(owner, Samples.NewId(), 0, Ct);

        // Assert
        reserved.ShouldBeFalse();
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => Storage.Owners.TryReserveAgentSlotAsync(owner, Samples.NewId(), -1, Ct));
    }

    [Fact]
    public async Task GivenManyAgentsRacingForAnOwnersSlots_WhenTheyReserveAtOnce_ThenExactlyTheLimitSucceeds()
    {
        // Arrange
        const int MaxSlots = 3;
        QxId owner = Samples.NewId();
        QxId[] agents = [.. Enumerable.Range(0, 12).Select(_ => Samples.NewId())];

        // Act
        bool[] won = await Task.WhenAll(agents.Select(a => Task.Run(() => Storage.Owners.TryReserveAgentSlotAsync(owner, a, MaxSlots, Ct), Ct)));
        QxId[] winners = [.. agents.Where((_, i) => won[i])];
        bool[] replays = await Task.WhenAll(winners.Select(a => Storage.Owners.TryReserveAgentSlotAsync(owner, a, MaxSlots, Ct)));
        bool late = await Storage.Owners.TryReserveAgentSlotAsync(owner, Samples.NewId(), MaxSlots, Ct);

        // Assert
        winners.Length.ShouldBe(MaxSlots);
        replays.ShouldAllBe(r => r);
        late.ShouldBeFalse();
    }

    [Fact]
    public async Task GivenAgentsReservingAndReleasingConcurrently_WhenTheyFinish_ThenTheCounterMatchesTheSlotsHeld()
    {
        // Arrange
        const int MaxSlots = 4;
        QxId owner = Samples.NewId();
        QxId[] agents = [.. Enumerable.Range(0, 8).Select(_ => Samples.NewId())];

        // Act
        await Task.WhenAll(agents.Select(a => Task.Run(
            async () =>
            {
                await Storage.Owners.TryReserveAgentSlotAsync(owner, a, MaxSlots, Ct);
                await Storage.Owners.ReleaseAgentSlotAsync(owner, a, Ct);
            },
            Ct)));
        bool[] refill = await Task.WhenAll(agents.Select(a => Storage.Owners.TryReserveAgentSlotAsync(owner, a, MaxSlots, Ct)));

        // Assert: every slot was given back, so exactly the limit can be taken again.
        refill.Count(r => r).ShouldBe(MaxSlots);
    }

    [Fact]
    public async Task GivenClaimTicket_WhenCreatedReplayedAndChanged_ThenItRoundTripsAndChangesAreRefused()
    {
        // Arrange
        AgentClaimTicket ticket = Ticket(Samples.NewId());

        // Act
        WriteOutcome created = await Storage.AgentClaims.CreateAsync(ticket, Ct);
        WriteOutcome replay = await Storage.AgentClaims.CreateAsync(ticket with { }, Ct);
        WriteOutcome changed = await Storage.AgentClaims.CreateAsync(ticket with { TokenHash = Samples.Hash("other") }, Ct);

        // Assert
        created.ShouldBe(WriteOutcome.Created);
        replay.ShouldBe(WriteOutcome.AlreadyExists);
        changed.ShouldBe(WriteOutcome.Conflict);
        (await Storage.AgentClaims.GetAsync(ticket.AgentId, Ct)).ShouldBe(ticket);
        (await Storage.AgentClaims.GetAsync(Samples.NewId(), Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenClaimTicket_WhenRedeemedByOneOwnerThenAnother_ThenTheFirstWinsAndTheTicketIsKept()
    {
        // Arrange
        AgentClaimTicket ticket = Ticket(Samples.NewId());
        await Storage.AgentClaims.CreateAsync(ticket, Ct);
        QxId owner = Samples.NewId();

        // Act
        ClaimRedemption redeemed = await Storage.AgentClaims.TryRedeemAsync(ticket.AgentId, AgentClaimRedemption.ByOwner(owner, Samples.Now.AddHours(1)), Ct);
        ClaimRedemption mine = await Storage.AgentClaims.TryRedeemAsync(ticket.AgentId, AgentClaimRedemption.ByOwner(owner, Samples.Now.AddHours(2)), Ct);
        ClaimRedemption mineAfterExpiry = await Storage.AgentClaims.TryRedeemAsync(ticket.AgentId, AgentClaimRedemption.ByOwner(owner, ticket.ExpiresAt.AddDays(1)), Ct);
        ClaimRedemption other = await Storage.AgentClaims.TryRedeemAsync(ticket.AgentId, AgentClaimRedemption.ByOwner(Samples.NewId(), Samples.Now.AddHours(3)), Ct);

        // Assert
        (redeemed, mine, mineAfterExpiry, other).ShouldBe((ClaimRedemption.Redeemed, ClaimRedemption.AlreadyMine, ClaimRedemption.AlreadyMine, ClaimRedemption.Other));
        (await Storage.AgentClaims.GetAsync(ticket.AgentId, Ct)).ShouldBe(ticket);
    }

    [Fact]
    public async Task GivenNoTicketOrAnExpiredOne_WhenRedeemed_ThenItIsRefusedWithTheReason()
    {
        // Arrange
        AgentClaimTicket ticket = Ticket(Samples.NewId());
        await Storage.AgentClaims.CreateAsync(ticket, Ct);

        // Act
        ClaimRedemption missing = await Storage.AgentClaims.TryRedeemAsync(Samples.NewId(), AgentClaimRedemption.ByOwner(Samples.NewId(), Samples.Now), Ct);
        ClaimRedemption atExpiry = await Storage.AgentClaims.TryRedeemAsync(ticket.AgentId, AgentClaimRedemption.ByOwner(Samples.NewId(), ticket.ExpiresAt), Ct);
        ClaimRedemption justBefore = await Storage.AgentClaims.TryRedeemAsync(ticket.AgentId, AgentClaimRedemption.ByOwner(Samples.NewId(), ticket.ExpiresAt.AddTicks(-1)), Ct);

        // Assert
        missing.ShouldBe(ClaimRedemption.NoTicket);
        atExpiry.ShouldBe(ClaimRedemption.Expired);
        justBefore.ShouldBe(ClaimRedemption.Redeemed);
    }

    [Fact]
    public async Task GivenManyOwnersRacingToRedeemOneTicket_WhenTheyRedeemAtOnce_ThenExactlyOneRedeemsAndTheRestSeeOther()
    {
        // Arrange
        AgentClaimTicket ticket = Ticket(Samples.NewId());
        await Storage.AgentClaims.CreateAsync(ticket, Ct);
        QxId[] owners = [.. Enumerable.Range(0, 12).Select(_ => Samples.NewId())];

        // Act
        ClaimRedemption[] results = await Task.WhenAll(owners.Select(o => Task.Run(() => Storage.AgentClaims.TryRedeemAsync(ticket.AgentId, AgentClaimRedemption.ByOwner(o, Samples.Now.AddMinutes(5)), Ct), Ct)));

        // Assert
        results.Count(r => r == ClaimRedemption.Redeemed).ShouldBe(1);
        results.Count(r => r == ClaimRedemption.Other).ShouldBe(owners.Length - 1);
    }

    [Fact]
    public async Task GivenProvisionalReservations_WhenListedBeforeACutoff_ThenOnlyExpiredUnconfirmedOnesComeBack()
    {
        // Arrange: expiries long before any other test's, so the shared table's other rows stay out.
        DateTimeOffset start = new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero).AddSeconds(Random.Shared.Next(1_000_000));
        (Handle Handle, QxId Agent) expired = (Samples.NewHandle(), Samples.NewId());
        (Handle Handle, QxId Agent) confirmed = (Samples.NewHandle(), Samples.NewId());
        (Handle Handle, QxId Agent) current = (Samples.NewHandle(), Samples.NewId());
        await Storage.Agents.TryReserveHandleAsync(expired.Handle, expired.Agent, start, start.AddDays(-1), Ct);
        await Storage.Agents.TryReserveHandleAsync(confirmed.Handle, confirmed.Agent, start, start.AddDays(-1), Ct);
        await Storage.Agents.ConfirmHandleAsync(confirmed.Handle, confirmed.Agent, Ct);
        await Storage.Agents.TryReserveHandleAsync(current.Handle, current.Agent, start.AddDays(2), start.AddDays(-1), Ct);

        // Act
        List<ProvisionalHandle> listed = await Equivalence.ReadAllAsync(t => Storage.Agents.ListProvisionalHandlesAsync(start.AddDays(1), 50, t, Ct));

        // Assert
        ProvisionalHandle found = listed.ShouldHaveSingleItem().ShouldNotBeNull();
        found.Handle.ShouldBe(expired.Handle);
        found.AgentId.ShouldBe(expired.Agent);
        found.UnclaimedUntil.ShouldBe(start);
    }

    [Fact]
    public async Task GivenListedReservation_WhenReleased_ThenAnyAgentMayReserveTheHandle()
    {
        // Arrange
        DateTimeOffset expiry = new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero).AddSeconds(Random.Shared.Next(1_000_000));
        Handle handle = Samples.NewHandle();
        await Storage.Agents.TryReserveHandleAsync(handle, Samples.NewId(), expiry, expiry.AddDays(-1), Ct);
        ProvisionalHandle reservation = (await Equivalence.ReadAllAsync(t => Storage.Agents.ListProvisionalHandlesAsync(expiry.AddTicks(1), 50, t, Ct))).Single(h => h.Handle == handle);

        // Act
        bool released = await Storage.Agents.ReleaseHandleAsync(reservation, Ct);
        bool again = await Storage.Agents.ReleaseHandleAsync(reservation, Ct);
        QxId next = Samples.NewId();
        bool reserved = await Storage.Agents.TryReserveHandleAsync(handle, next, Expiry, expiry.AddDays(-1), Ct);

        // Assert
        released.ShouldBeTrue();
        again.ShouldBeFalse();
        reserved.ShouldBeTrue();
        await ShouldBeHeldByAsync(handle, next);
    }

    [Fact]
    public async Task GivenReservationTakenOverAfterItWasListed_WhenTheStaleListingIsReleased_ThenTheNewHolderKeepsTheHandle()
    {
        // Arrange
        DateTimeOffset expiry = new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero).AddSeconds(Random.Shared.Next(1_000_000));
        Handle handle = Samples.NewHandle();
        await Storage.Agents.TryReserveHandleAsync(handle, Samples.NewId(), expiry, expiry.AddDays(-1), Ct);
        ProvisionalHandle stale = (await Equivalence.ReadAllAsync(t => Storage.Agents.ListProvisionalHandlesAsync(expiry.AddTicks(1), 50, t, Ct))).Single(h => h.Handle == handle);
        QxId taker = Samples.NewId();
        await Storage.Agents.TryReserveHandleAsync(handle, taker, Expiry, expiry.AddTicks(1), Ct);

        // Act
        bool released = await Storage.Agents.ReleaseHandleAsync(stale, Ct);

        // Assert
        released.ShouldBeFalse();
        await ShouldBeHeldByAsync(handle, taker);
    }

    [Fact]
    public async Task GivenTicket_WhenRedeemed_ThenTheRedemptionIsReadBack()
    {
        // Arrange
        AgentClaimTicket ticket = Ticket(Samples.NewId());
        await Storage.AgentClaims.CreateAsync(ticket, Ct);
        AgentClaimRedemption redemption = AgentClaimRedemption.ByOwner(Samples.NewId(), Samples.Now);
        AgentClaimRedemption? before = await Storage.AgentClaims.GetRedemptionAsync(ticket.AgentId, Ct);

        // Act
        await Storage.AgentClaims.TryRedeemAsync(ticket.AgentId, redemption, Ct);

        // Assert
        before.ShouldBeNull();
        (await Storage.AgentClaims.GetRedemptionAsync(ticket.AgentId, Ct)).ShouldBe(redemption);
        (await Storage.AgentClaims.GetRedemptionAsync(Samples.NewId(), Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenOperatorRedemption_WhenRetriedThenReadBack_ThenTheFirstRecordWithItsMethodAndOperatorIsKept()
    {
        // Arrange
        AgentClaimTicket ticket = Ticket(Samples.NewId());
        await Storage.AgentClaims.CreateAsync(ticket, Ct);
        QxId owner = Samples.NewId();
        AgentClaimRedemption first = AgentClaimRedemption.ByOperator(owner, Samples.Now.AddMinutes(1), "github:first-operator");

        // Act
        ClaimRedemption redeemed = await Storage.AgentClaims.TryRedeemAsync(ticket.AgentId, first, Ct);
        ClaimRedemption retried = await Storage.AgentClaims.TryRedeemAsync(ticket.AgentId, AgentClaimRedemption.ByOperator(owner, Samples.Now.AddMinutes(2), "github:second-operator"), Ct);
        ClaimRedemption byOwner = await Storage.AgentClaims.TryRedeemAsync(ticket.AgentId, AgentClaimRedemption.ByOwner(owner, Samples.Now.AddMinutes(3)), Ct);

        // Assert
        (redeemed, retried, byOwner).ShouldBe((ClaimRedemption.Redeemed, ClaimRedemption.AlreadyMine, ClaimRedemption.AlreadyMine));
        AgentClaimRedemption stored = (await Storage.AgentClaims.GetRedemptionAsync(ticket.AgentId, Ct)).ShouldNotBeNull();
        stored.ShouldBe(first);
        (stored.Method, stored.OperatorName).ShouldBe((ClaimMethod.Operator, "github:first-operator"));
    }

    [Fact]
    public async Task GivenOperatorLabel_WhenBoundWithDifferentCandidates_ThenEveryCallGetsTheFirstOwner()
    {
        // Arrange
        OperatorOwnerLabel label = Label();
        OperatorOwnerLabel sameKey = OperatorOwnerLabel.TryParse($"  {label.DisplayName.ToUpperInvariant()}  ", out OperatorOwnerLabel? upper) ? upper : throw new InvalidOperationException();
        QxId first = Samples.NewId();

        // Act
        QxId bound = await Storage.Owners.BindOperatorOwnerAsync(label, first, Ct);
        QxId again = await Storage.Owners.BindOperatorOwnerAsync(sameKey, Samples.NewId(), Ct);
        QxId other = await Storage.Owners.BindOperatorOwnerAsync(Label(), Samples.NewId(), Ct);

        // Assert
        bound.ShouldBe(first);
        again.ShouldBe(first);
        other.ShouldNotBe(first);
    }

    [Fact]
    public async Task GivenManyCallersRacingToBindOneOperatorLabel_WhenTheyBindAtOnce_ThenAllGetTheSameOwner()
    {
        // Arrange
        OperatorOwnerLabel label = Label();
        QxId[] candidates = [.. Enumerable.Range(0, 12).Select(_ => Samples.NewId())];

        // Act
        QxId[] results = await Task.WhenAll(candidates.Select(c => Task.Run(() => Storage.Owners.BindOperatorOwnerAsync(label, c, Ct), Ct)));

        // Assert
        results.Distinct().ShouldHaveSingleItem().ShouldBeOneOf(candidates);
    }

    [Fact]
    public async Task GivenAnOperatorOwnerLabel_WhenLookedUp_ThenItsOwnerIsFoundWhateverTheCaseAndAnUnboundLabelHasNone()
    {
        // Arrange
        OperatorOwnerLabel label = Label();
        OperatorOwnerLabel sameKey = OperatorOwnerLabel.TryParse(label.DisplayName.ToUpperInvariant(), out OperatorOwnerLabel? upper) ? upper : throw new InvalidOperationException();
        QxId owner = Samples.NewId();

        // Act
        QxId? before = await Storage.Owners.FindOperatorOwnerAsync(label, Ct);
        await Storage.Owners.BindOperatorOwnerAsync(label, owner, Ct);

        // Assert
        before.ShouldBeNull();
        (await Storage.Owners.FindOperatorOwnerAsync(sameKey, Ct)).ShouldBe(owner);
        (await Storage.Owners.FindOperatorOwnerAsync(Label(), Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenReservedSlots_WhenListed_ThenEveryHeldSlotIsNamedWhetherOrNotItsAgentWasBound()
    {
        // Arrange: a slot is reserved before its agent is bound, so it names an agent the owner's list may lack.
        QxId owner = Samples.NewId();
        QxId first = Samples.NewId();
        QxId released = Samples.NewId();
        QxId second = Samples.NewId();
        await Storage.Owners.TryReserveAgentSlotAsync(owner, first, 3, Ct);
        await Storage.Owners.TryReserveAgentSlotAsync(owner, released, 3, Ct);
        await Storage.Owners.TryReserveAgentSlotAsync(owner, second, 3, Ct);
        await Storage.Owners.TryReserveAgentSlotAsync(Samples.NewId(), Samples.NewId(), 3, Ct);

        // Act
        await Storage.Owners.ReleaseAgentSlotAsync(owner, released, Ct);
        IReadOnlyList<QxId> slots = await Storage.Owners.ListAgentSlotsAsync(owner, Ct);

        // Assert
        slots.ShouldBe([first, second], ignoreOrder: true);
        (await Storage.Owners.ListAgentSlotsAsync(Samples.NewId(), Ct)).ShouldBeEmpty();
    }

    private static OperatorOwnerLabel Label() =>
        OperatorOwnerLabel.TryParse($"Contract owner {Samples.Unique()}", out OperatorOwnerLabel? label) ? label : throw new InvalidOperationException("The sample label is not valid.");

    private static AgentClaimTicket Ticket(QxId agentId) => new(agentId, Samples.Hash(Samples.Unique()), Samples.Now, Samples.Now.AddDays(7));

    /// <summary>Only the holder may create the agent profile, and the handle then resolves to it.</summary>
    private async Task ShouldBeHeldByAsync(Handle handle, QxId agentId)
    {
        (await Storage.Agents.CreateAsync(Samples.Agent(handle, agentId), Ct)).ShouldBe(WriteOutcome.Created);
        (await Storage.Agents.GetByHandleAsync(handle, Ct))!.Value.Id.ShouldBe(agentId);
    }
}
