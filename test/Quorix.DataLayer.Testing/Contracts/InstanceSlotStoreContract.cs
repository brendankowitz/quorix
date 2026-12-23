// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>
/// The <see cref="IInstanceSlotStore"/> contract: one holder per slot while its lease is unexpired, takeover
/// only after expiry, and renewal and release only by the version that holds it. Each test uses its own pool.
/// </summary>
public abstract class InstanceSlotStoreContract(IStorageFactory factory) : StorageContract(factory)
{
    private static readonly DateTimeOffset Now = Samples.Now;

    private IInstanceSlotStore Store => Storage.InstanceSlots;

    [Fact]
    public async Task GivenAHeldSlot_WhenAnotherClaimsIt_ThenItIsRefusedUntilTheLeaseExpires()
    {
        // Arrange
        string pool = Pool();
        Versioned<InstanceSlotLease>? first = await Store.TryClaimAsync(new InstanceSlotLease(pool, 4, "a", Now.AddMinutes(1)), Now, Ct);

        // Act
        Versioned<InstanceSlotLease>? whileHeld = await Store.TryClaimAsync(new InstanceSlotLease(pool, 4, "b", Now.AddMinutes(2)), Now.AddSeconds(59), Ct);
        Versioned<InstanceSlotLease>? afterExpiry = await Store.TryClaimAsync(new InstanceSlotLease(pool, 4, "b", Now.AddMinutes(3)), Now.AddMinutes(1), Ct);
        Versioned<InstanceSlotLease>? otherSlot = await Store.TryClaimAsync(new InstanceSlotLease(pool, 5, "c", Now.AddMinutes(1)), Now, Ct);

        // Assert
        first.ShouldNotBeNull().Value.Holder.ShouldBe("a");
        whileHeld.ShouldBeNull();
        afterExpiry.ShouldNotBeNull().Value.Holder.ShouldBe("b");
        otherSlot.ShouldNotBeNull();
    }

    [Fact]
    public async Task GivenASlotTakenOver_WhenTheOldHolderRenewsOrReleases_ThenTheNewHolderKeepsIt()
    {
        // Arrange
        string pool = Pool();
        Versioned<InstanceSlotLease> old = (await Store.TryClaimAsync(new InstanceSlotLease(pool, 0, "old", Now.AddMinutes(1)), Now, Ct)).ShouldNotBeNull();
        Versioned<InstanceSlotLease> current = (await Store.TryClaimAsync(new InstanceSlotLease(pool, 0, "new", Now.AddMinutes(5)), Now.AddMinutes(2), Ct)).ShouldNotBeNull();

        // Act
        Versioned<InstanceSlotLease>? staleRenewal = await Store.TryRenewAsync(old.Value with { ExpiresAt = Now.AddMinutes(10) }, old.Version, Ct);
        Versioned<InstanceSlotLease>? staleRelease = await Store.TryRenewAsync(old.Value with { ExpiresAt = Now.AddMinutes(2) }, old.Version, Ct);
        Versioned<InstanceSlotLease>? third = await Store.TryClaimAsync(new InstanceSlotLease(pool, 0, "third", Now.AddMinutes(6)), Now.AddMinutes(3), Ct);
        Versioned<InstanceSlotLease>? renewal = await Store.TryRenewAsync(current.Value with { ExpiresAt = Now.AddMinutes(9) }, current.Version, Ct);

        // Assert
        staleRenewal.ShouldBeNull();
        staleRelease.ShouldBeNull();
        third.ShouldBeNull();
        renewal.ShouldNotBeNull().Value.ExpiresAt.ShouldBe(Now.AddMinutes(9));
    }

    [Fact]
    public async Task GivenALeaseShortenedOnRelease_WhenClaimed_ThenItIsFreeOnlyAfterTheShortenedExpiry()
    {
        // Arrange
        string pool = Pool();
        Versioned<InstanceSlotLease> held = (await Store.TryClaimAsync(new InstanceSlotLease(pool, QxId.MaxGeneratorInstance, "a", Now.AddMinutes(1)), Now, Ct)).ShouldNotBeNull();
        (await Store.TryRenewAsync(held.Value with { ExpiresAt = Now.AddSeconds(20) }, held.Version, Ct)).ShouldNotBeNull();

        // Act
        Versioned<InstanceSlotLease>? early = await Store.TryClaimAsync(new InstanceSlotLease(pool, QxId.MaxGeneratorInstance, "b", Now.AddMinutes(1)), Now.AddSeconds(10), Ct);
        Versioned<InstanceSlotLease>? after = await Store.TryClaimAsync(new InstanceSlotLease(pool, QxId.MaxGeneratorInstance, "b", Now.AddMinutes(2)), Now.AddSeconds(21), Ct);

        // Assert
        early.ShouldBeNull();
        after.ShouldNotBeNull().Value.Holder.ShouldBe("b");
    }

    [Fact]
    public async Task GivenOneExpiredSlot_WhenClaimedConcurrently_ThenExactlyOneClaimWins()
    {
        // Arrange
        string pool = Pool();
        await Store.TryClaimAsync(new InstanceSlotLease(pool, 7, "gone", Now), Now.AddMinutes(-1), Ct);

        // Act
        Versioned<InstanceSlotLease>?[] claims = await Task.WhenAll(Enumerable.Range(0, 8).Select(i =>
            Store.TryClaimAsync(new InstanceSlotLease(pool, 7, "c" + i, Now.AddMinutes(1)), Now.AddSeconds(1), Ct)));

        // Assert
        claims.Count(c => c is not null).ShouldBe(1);
    }

    private static string Pool() => "p" + Samples.Unique(12);
}
