// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Units;

namespace Quorix.Domain.Tests.Nodes;

/// <summary>INV-6: published content never changes; a change is a new version referencing the old one.</summary>
public sealed class VersioningTests
{
    [Fact]
    public void GivenAPublishedThesis_WhenRevised_ThenANewVersionReferencesTheOldAndTheOldIsUnchanged()
    {
        // Arrange
        Thesis original = Samples.Thesis();
        Claim[] originalClaims = [.. original.Claims];
        Claim changedKill = Samples.TextClaim("Payout ratio stays below 90%");

        // Act
        Thesis revised = original.Revise(t => t with { Claims = [changedKill], Summary = "Revised view." }, Samples.Now.AddDays(3));

        // Assert
        revised.Id.ShouldBe(original.Id);
        revised.Version.ShouldBe(2);
        revised.Supersedes.ShouldBe(new VersionRef(original.Id, 1));
        revised.PublishedAt.ShouldBe(Samples.Now.AddDays(3));
        revised.Validate().ShouldBeEmpty();

        original.Version.ShouldBe(1);
        original.Supersedes.ShouldBeNull();
        original.Summary.ShouldNotBe("Revised view.");
        original.Claims.ShouldBe(originalClaims);
        original.PublishedAt.ShouldBe(Samples.Now);
    }

    [Fact]
    public void GivenARevisionThatReusesAPublishedClaimId_WhenRevised_ThenItIsRefused()
    {
        // Arrange
        Thesis original = Samples.Thesis();
        Claim edited = original.Claims[0] with { Target = MetricValue.FromDecimal(80m) };

        // Act / Assert
        Should.Throw<ArgumentException>(() => original.Revise(t => t with { Claims = [edited] }, Samples.Now))
            .Message.ShouldStartWith("Give every claim in a revision a new ID");
    }

    [Fact]
    public void GivenARevisionToAnotherInstrument_WhenRevised_ThenItIsRefused()
    {
        // Arrange
        Thesis original = Samples.Thesis();

        // Act / Assert
        Should.Throw<ArgumentException>(() =>
            original.Revise(t => t with { Instrument = InstrumentRef.Create("NYSE", "PEP"), Claims = [Samples.PriceClaim()] }, Samples.Now));
    }

    [Fact]
    public void GivenARevisionToAnotherOwner_WhenRevised_ThenItIsRefused()
    {
        // Arrange
        Thesis original = Samples.Thesis();

        // Act / Assert
        Should.Throw<ArgumentException>(() =>
            original.Revise(t => t with { OwnerId = Samples.Id(), Claims = [Samples.PriceClaim()] }, Samples.Now));
    }

    [Fact]
    public void GivenADefaultArraySetThroughWith_WhenRead_ThenItIsEmptyNotDefault()
    {
        // Act
        Thesis thesis = Samples.Thesis() with { Evidence = default, Claims = default };

        // Assert
        thesis.Evidence.IsDefault.ShouldBeFalse();
        thesis.Evidence.ShouldBeEmpty();
        thesis.Validate().ShouldHaveSingleItem().Path.ShouldBe("claims");
    }

    [Fact]
    public void GivenAThesisVersionThatSkipsAVersion_WhenValidated_ThenItIsRejected()
    {
        // Arrange
        Thesis original = Samples.Thesis();
        Thesis skipped = original with { Version = 3, Supersedes = new VersionRef(original.Id, 1) };

        // Act / Assert
        skipped.Validate().ShouldHaveSingleItem().Path.ShouldBe("supersedes");
    }

    [Fact]
    public void GivenAStrategy_WhenRevised_ThenTheNewVersionAmendsTheOld()
    {
        // Arrange
        Strategy original = Samples.Strategy();
        NodeRef because = new(NodeType.Learning, Samples.Id());

        // Act
        Strategy revised = original.Revise(s => s with { Summary = "Tighter gates.", BecauseOf = [because] }, Samples.Now.AddDays(1));

        // Assert
        revised.Version.ShouldBe(2);
        revised.Amends.ShouldBe(original.Ref);
        revised.Validate().ShouldBeEmpty();
        original.Version.ShouldBe(1);
        original.BecauseOf.ShouldBeEmpty();
    }
}
