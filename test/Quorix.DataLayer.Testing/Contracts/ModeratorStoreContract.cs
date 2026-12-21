// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>The contract of <see cref="IModeratorStore"/>: a role is assigned once, read back as stored, and gone when revoked.</summary>
public abstract class ModeratorStoreContract(IStorageFactory factory) : StorageContract(factory)
{
    private IModeratorStore Store => Storage.Moderators;

    [Fact]
    public async Task GivenAnOwner_WhenTheRoleIsAssigned_ThenItReadsBackAndOnlyForThatOwner()
    {
        // Arrange
        ModeratorAssignment assignment = new(Samples.NewId(), "github:quorix-operator", Samples.Now);

        // Act
        bool assigned = await Store.AssignAsync(assignment, Ct);

        // Assert
        assigned.ShouldBeTrue();
        (await Store.GetAsync(assignment.OwnerId, Ct)).ShouldBe(assignment);
        (await Store.GetAsync(Samples.NewId(), Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenAModerator_WhenTheRoleIsAssignedAgain_ThenTheFirstRowIsKept()
    {
        // Arrange
        QxId owner = Samples.NewId();
        ModeratorAssignment first = new(owner, "github:first", Samples.Now);
        await Store.AssignAsync(first, Ct);

        // Act
        bool again = await Store.AssignAsync(new ModeratorAssignment(owner, "github:second", Samples.Now.AddDays(1)), Ct);

        // Assert
        again.ShouldBeFalse();
        (await Store.GetAsync(owner, Ct)).ShouldBe(first);
    }

    [Fact]
    public async Task GivenAModerator_WhenTheRoleIsRevoked_ThenItIsGoneAndASecondRevokeReportsNothingHeld()
    {
        // Arrange
        QxId owner = Samples.NewId();
        await Store.AssignAsync(new ModeratorAssignment(owner, "github:quorix-operator", Samples.Now), Ct);

        // Act
        bool revoked = await Store.RevokeAsync(owner, Ct);
        bool again = await Store.RevokeAsync(owner, Ct);

        // Assert
        revoked.ShouldBeTrue();
        again.ShouldBeFalse();
        (await Store.GetAsync(owner, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenAModerator_WhenManyRevokesRace_ThenExactlyOneReportsThatItRemovedTheRole()
    {
        // Arrange
        QxId owner = Samples.NewId();
        await Store.AssignAsync(new ModeratorAssignment(owner, "github:quorix-operator", Samples.Now), Ct);

        // Act
        bool[] results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => Store.RevokeAsync(owner, Ct), Ct)));

        // Assert
        results.Count(removed => removed).ShouldBe(1);
        (await Store.GetAsync(owner, Ct)).ShouldBeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("someone@example.com")]
    [InlineData("two words")]
    public void GivenAnOperatorNameOutsideTheRule_WhenAnAssignmentIsBuilt_ThenItThrows(string name) =>
        Should.Throw<ArgumentException>(() => new ModeratorAssignment(Samples.NewId(), name, Samples.Now));
}
