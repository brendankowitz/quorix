// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Network;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>
/// The <see cref="INetworkSanctionStore"/> contract: an append-only log with an active set that a lift or
/// expiry removes from. The active set is shared by every test, so assertions look only at their own IDs.
/// </summary>
public abstract class NetworkSanctionStoreContract(IStorageFactory factory) : StorageContract(factory)
{
    private static readonly DateTimeOffset Now = Samples.Now;

    private INetworkSanctionStore Store => Storage.NetworkSanctions;

    [Fact]
    public async Task GivenAppendedBlock_WhenReadAndListed_ThenItRoundTripsAndIsInForce()
    {
        // Arrange
        NetworkSanction block = Sanction("203.0.113.0/24", NetworkSanctionAction.Block);

        // Act
        WriteOutcome outcome = await Store.AppendAsync(block, Ct);
        NetworkSanction? read = await Store.GetAsync(block.Id, Ct);
        IReadOnlyList<NetworkSanction> inForce = await Store.ListInForceAsync(Now, Ct);

        // Assert
        outcome.ShouldBe(WriteOutcome.Created);
        read.ShouldBe(block);
        inForce.ShouldContain(block);
    }

    [Fact]
    public async Task GivenAppendedSanction_WhenReplayedOrReusedForAnother_ThenReplayIsAlreadyExistsAndReuseConflicts()
    {
        // Arrange
        NetworkSanction throttle = Sanction("2001:db8:1:2::/64", NetworkSanctionAction.Throttle);
        await Store.AppendAsync(throttle, Ct);

        // Act
        WriteOutcome replay = await Store.AppendAsync(throttle, Ct);
        WriteOutcome reuse = await Store.AppendAsync(throttle with { ReasonCode = "other" }, Ct);

        // Assert
        (replay, reuse).ShouldBe((WriteOutcome.AlreadyExists, WriteOutcome.Conflict));
    }

    [Fact]
    public async Task GivenLift_WhenAppended_ThenTheLiftedSanctionLeavesTheActiveSetAndBothStayInTheLog()
    {
        // Arrange
        NetworkSanction block = Sanction("198.51.100.7/32", NetworkSanctionAction.Block);
        await Store.AppendAsync(block, Ct);
        NetworkSanction lift = Sanction("198.51.100.7/32", NetworkSanctionAction.Lift) with { Supersedes = block.Id };

        // Act
        WriteOutcome lifted = await Store.AppendAsync(lift, Ct);
        WriteOutcome replay = await Store.AppendAsync(lift, Ct);
        IReadOnlyList<NetworkSanction> inForce = await Store.ListInForceAsync(Now, Ct);

        // Assert
        (lifted, replay).ShouldBe((WriteOutcome.Created, WriteOutcome.AlreadyExists));
        inForce.ShouldNotContain(s => s.Id == block.Id || s.Id == lift.Id);
        (await Store.GetAsync(block.Id, Ct)).ShouldBe(block);
        (await Store.GetAsync(lift.Id, Ct)).ShouldBe(lift);
        (await Store.GetLiftAsync(block.Id, Ct)).ShouldBe(lift);
        (await Store.GetLiftAsync(lift.Id, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenALiftedSanction_WhenAnotherLiftOfItIsAppended_ThenItConflictsAndTheFirstLiftStands()
    {
        // Arrange
        NetworkSanction throttle = Sanction("203.0.113.0/24", NetworkSanctionAction.Throttle);
        await Store.AppendAsync(throttle, Ct);
        NetworkSanction first = Sanction("203.0.113.0/24", NetworkSanctionAction.Lift) with { Supersedes = throttle.Id };
        NetworkSanction second = Sanction("203.0.113.0/24", NetworkSanctionAction.Lift) with { Supersedes = throttle.Id };
        (await Store.AppendAsync(first, Ct)).ShouldBe(WriteOutcome.Created);

        // Act
        WriteOutcome outcome = await Store.AppendAsync(second, Ct);

        // Assert
        outcome.ShouldBe(WriteOutcome.Conflict);
        (await Store.GetAsync(second.Id, Ct)).ShouldBeNull();
        (await Store.GetLiftAsync(throttle.Id, Ct)).ShouldBe(first);
    }

    [Fact]
    public async Task GivenConcurrentLiftsOfOneSanction_WhenRaced_ThenExactlyOneIsRecorded()
    {
        // Arrange
        NetworkSanction block = Sanction("192.0.2.0/24", NetworkSanctionAction.Block);
        await Store.AppendAsync(block, Ct);
        NetworkSanction[] lifts = [.. Enumerable.Range(0, 6).Select(_ => Sanction("192.0.2.0/24", NetworkSanctionAction.Lift) with { Supersedes = block.Id })];

        // Act
        WriteOutcome[] outcomes = await Task.WhenAll(lifts.Select(l => Store.AppendAsync(l, Ct)));

        // Assert
        outcomes.Count(o => o == WriteOutcome.Created).ShouldBe(1);
        outcomes.Count(o => o == WriteOutcome.Conflict).ShouldBe(5);
        (await Store.GetLiftAsync(block.Id, Ct)).ShouldBe(lifts[Array.IndexOf(outcomes, WriteOutcome.Created)]);
    }

    [Fact]
    public async Task GivenExpiredOrFutureSanction_WhenListed_ThenNeitherIsInForceButTheFutureOneStaysActive()
    {
        // Arrange
        NetworkSanction expired = Sanction("192.0.2.0/24", NetworkSanctionAction.Block) with { StartsAt = Now.AddDays(-2), EndsAt = Now };
        NetworkSanction future = Sanction("192.0.2.0/25", NetworkSanctionAction.Throttle) with { StartsAt = Now.AddHours(1) };
        await Store.AppendAsync(expired, Ct);
        await Store.AppendAsync(future, Ct);

        // Act
        IReadOnlyList<NetworkSanction> now = await Store.ListInForceAsync(Now, Ct);
        IReadOnlyList<NetworkSanction> later = await Store.ListInForceAsync(Now.AddHours(2), Ct);

        // Assert
        now.ShouldNotContain(s => s.Id == expired.Id || s.Id == future.Id);
        later.ShouldContain(future);
        (await Store.GetAsync(expired.Id, Ct)).ShouldBe(expired);
    }

    private static NetworkSanction Sanction(string cidr, NetworkSanctionAction action) => new(
        Samples.NewId(),
        NetworkPrefix.Parse(cidr),
        action,
        "abuse.scraping",
        Samples.NewId(),
        Now.AddMinutes(-5),
        Now.AddDays(1),
        "2026-06-01",
        null);
}
