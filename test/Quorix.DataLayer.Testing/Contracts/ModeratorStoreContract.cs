// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>The contract of <see cref="IModeratorStore"/>: the operator's requests are applied in their own order whatever order they arrive in, and the role reads back as stored.</summary>
public abstract class ModeratorStoreContract(IStorageFactory factory) : StorageContract(factory)
{
    private IModeratorStore Store => Storage.Moderators;

    private const string Operator = "github:quorix-operator";

    [Fact]
    public async Task GivenAnOwner_WhenTheRoleIsAssigned_ThenItReadsBackAndOnlyForThatOwner()
    {
        // Arrange
        QxId owner = Samples.NewId();

        // Act
        ModeratorWrite assigned = await Store.ApplyAsync(Assign(owner, 1), Ct);

        // Assert
        assigned.ShouldBe(ModeratorWrite.Applied);
        (await Store.GetAsync(owner, Ct)).ShouldBe(new ModeratorAssignment(owner, Operator, Samples.Now));
        (await Store.GetAsync(Samples.NewId(), Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenAModerator_WhenTheRoleIsAssignedAgainLater_ThenWhoAssignedItFirstIsKept()
    {
        // Arrange
        QxId owner = Samples.NewId();
        await Store.ApplyAsync(Assign(owner, 1, "github:first"), Ct);

        // Act
        ModeratorWrite again = await Store.ApplyAsync(Assign(owner, 2, "github:second", day: 1), Ct);
        ModeratorWrite repeated = await Store.ApplyAsync(Assign(owner, 2, "github:second", day: 1), Ct);

        // Assert
        again.ShouldBe(ModeratorWrite.Unchanged);
        repeated.ShouldBe(ModeratorWrite.Unchanged, "the same request run twice is safe");
        (await Store.GetAsync(owner, Ct)).ShouldBe(new ModeratorAssignment(owner, "github:first", Samples.Now));
    }

    [Fact]
    public async Task GivenAModerator_WhenTheRoleIsRevoked_ThenItIsGoneAndASecondRevokeChangesNothing()
    {
        // Arrange
        QxId owner = Samples.NewId();
        await Store.ApplyAsync(Assign(owner, 1), Ct);

        // Act
        ModeratorWrite revoked = await Store.ApplyAsync(Revoke(owner, 2), Ct);
        ModeratorWrite again = await Store.ApplyAsync(Revoke(owner, 3), Ct);
        ModeratorWrite never = await Store.ApplyAsync(Revoke(Samples.NewId(), 1), Ct);

        // Assert
        revoked.ShouldBe(ModeratorWrite.Applied);
        again.ShouldBe(ModeratorWrite.Unchanged);
        never.ShouldBe(ModeratorWrite.Unchanged, "there was no role to remove");
        (await Store.GetAsync(owner, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenANewerRevoke_WhenAnOlderAssignArrivesAfterIt_ThenTheAssignIsStaleAndTheRoleStaysRevoked()
    {
        // Arrange: the operator assigned (run 5), then revoked (run 9). The assign's execution outlived its run and
        // lands last, with or without the role having been held in between.
        QxId held = Samples.NewId();
        QxId neverHeld = Samples.NewId();
        await Store.ApplyAsync(Assign(held, 1), Ct);
        await Store.ApplyAsync(Revoke(held, 9), Ct);
        await Store.ApplyAsync(Revoke(neverHeld, 9), Ct);

        // Act
        ModeratorWrite late = await Store.ApplyAsync(Assign(held, 5), Ct);
        ModeratorWrite lateToo = await Store.ApplyAsync(Assign(neverHeld, 5), Ct);
        ModeratorWrite newer = await Store.ApplyAsync(Assign(held, 10), Ct);

        // Assert
        late.ShouldBe(ModeratorWrite.Stale);
        lateToo.ShouldBe(ModeratorWrite.Stale, "a revocation is remembered even when there was no role to remove");
        (await Store.GetAsync(neverHeld, Ct)).ShouldBeNull();
        newer.ShouldBe(ModeratorWrite.Applied, "a request made after the revocation still assigns");
        (await Store.GetAsync(held, Ct)).ShouldNotBeNull();
    }

    [Fact]
    public async Task GivenANewerAssign_WhenAnOlderRevokeArrivesAfterIt_ThenTheRevokeIsStaleAndTheRoleStays()
    {
        // Arrange: assign (1), a revoke that is delayed (2), assign again (3) while the role is still held.
        QxId owner = Samples.NewId();
        await Store.ApplyAsync(Assign(owner, 1), Ct);
        (await Store.ApplyAsync(Assign(owner, 3), Ct)).ShouldBe(ModeratorWrite.Unchanged);

        // Act
        ModeratorWrite late = await Store.ApplyAsync(Revoke(owner, 2), Ct);
        ModeratorWrite sameOrderOtherWay = await Store.ApplyAsync(Revoke(owner, 3), Ct);

        // Assert
        late.ShouldBe(ModeratorWrite.Stale, "an assignment that changed nothing still counts as the latest request");
        sameOrderOtherWay.ShouldBe(ModeratorWrite.Stale, "one order names one request");
        (await Store.GetAsync(owner, Ct)).ShouldNotBeNull();
    }

    [Fact]
    public async Task GivenRequestsArrivingAtOnceInAnyOrder_WhenAllHaveBeenApplied_ThenTheOneWithTheGreatestOrderDecides()
    {
        // Arrange: twenty requests alternating assign and revoke; the last by order (20) is a revoke.
        QxId owner = Samples.NewId();
        ModeratorRoleChange[] changes = [.. Enumerable.Range(1, 20).Select(order => order % 2 == 1 ? Assign(owner, order) : Revoke(owner, order))];
        Random.Shared.Shuffle(changes);

        // Act
        ModeratorWrite[] results = await Task.WhenAll(changes.Select(change => Task.Run(() => Store.ApplyAsync(change, Ct), Ct)));
        ModeratorWrite afterwards = await Store.ApplyAsync(Assign(owner, 19), Ct);

        // Assert
        (await Store.GetAsync(owner, Ct)).ShouldBeNull("the request with the greatest order was a revocation");
        results[Array.FindIndex(changes, change => change.Order == 20)].ShouldNotBe(ModeratorWrite.Stale);
        afterwards.ShouldBe(ModeratorWrite.Stale);
    }

    [Theory]
    [InlineData("")]
    [InlineData("someone@example.com")]
    [InlineData("two words")]
    public void GivenAnOperatorNameOutsideTheRule_WhenAnAssignmentOrAChangeIsBuilt_ThenItThrows(string name)
    {
        Should.Throw<ArgumentException>(() => new ModeratorAssignment(Samples.NewId(), name, Samples.Now));
        Should.Throw<ArgumentException>(() => new ModeratorRoleChange(Samples.NewId(), true, name, Samples.Now, 1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void GivenAnOrderThatIsNotPositive_WhenAChangeIsBuilt_ThenItThrows(long order) =>
        Should.Throw<ArgumentOutOfRangeException>(() => new ModeratorRoleChange(Samples.NewId(), true, Operator, Samples.Now, order));

    private static ModeratorRoleChange Assign(QxId owner, long order, string by = Operator, int day = 0) => new(owner, true, by, Samples.Now.AddDays(day), order);

    private static ModeratorRoleChange Revoke(QxId owner, long order) => new(owner, false, Operator, Samples.Now, order);
}
