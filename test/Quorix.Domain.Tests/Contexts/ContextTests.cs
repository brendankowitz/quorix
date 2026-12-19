// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using CsCheck;
using Quorix.Domain.Contexts;

namespace Quorix.Domain.Tests.Contexts;

public sealed class ContextTests
{
    private static readonly string[] Sectors = ["consumer_staples", "energy", "semiconductors", "layer1", "banks"];

    [Fact]
    public void GivenTheSameTagsInAnyOrder_WhenContextsAreBuilt_ThenTheyAreEqualWithTheSameHash()
    {
        Gen.Shuffle(Sectors).Sample(shuffled =>
        {
            // Arrange
            Context ordered = Context.Any.With(ContextDimension.Market, "US", "ASX").With(ContextDimension.Sector, Sectors);

            // Act
            Context reordered = Context.Any.With(ContextDimension.Sector, shuffled).With(ContextDimension.Market, "ASX", "US", "US");

            // Assert
            reordered.ShouldBe(ordered);
            reordered.Hash.ShouldBe(ordered.Hash);
            reordered.Canonical.ShouldBe(ordered.Canonical);
        });
    }

    [Fact]
    public void GivenAContext_WhenRendered_ThenTheCanonicalFormListsNonEmptyDimensionsInOrder()
    {
        // Act
        Context context = Context.Any.With(ContextDimension.Sector, "consumer_staples").With(ContextDimension.Market, "US", "ASX");

        // Assert
        context.Canonical.ShouldBe("market=ASX,US;sector=consumer_staples");
        context.Hash.Length.ShouldBe(16);
        Context.Any.Canonical.ShouldBeEmpty();
    }

    [Fact]
    public void GivenDifferentContexts_WhenHashed_ThenTheHashesDiffer()
    {
        // Act
        Context us = Context.Any.With(ContextDimension.Market, "US");
        Context asx = Context.Any.With(ContextDimension.Market, "ASX");

        // Assert
        us.Hash.ShouldNotBe(asx.Hash);
        us.ShouldNotBe(asx);
    }

    [Fact]
    public void GivenUsAndAsxConsumerStaples_WhenCompared_ThenTheyAreNeighbours()
    {
        // Arrange
        Context us = Context.Any.With(ContextDimension.Market, "US").With(ContextDimension.Sector, "consumer_staples");
        Context asx = Context.Any.With(ContextDimension.Market, "ASX").With(ContextDimension.Sector, "consumer_staples");

        // Act
        int shared = us.SharedDimensions(asx);

        // Assert
        shared.ShouldBe(6);
        us.IsNeighbourOf(asx).ShouldBeTrue();
        us.IsNeighbourOf(us).ShouldBeFalse();
    }

    [Fact]
    public void GivenContextsDifferingInFourDimensions_WhenCompared_ThenTheyAreNotNeighbours()
    {
        // Arrange
        Context a = Context.Any
            .With(ContextDimension.Market, "US").With(ContextDimension.AssetClass, "equity")
            .With(ContextDimension.Sector, "energy").With(ContextDimension.Horizon, "days");
        Context b = Context.Any
            .With(ContextDimension.Market, "ASX").With(ContextDimension.AssetClass, "crypto")
            .With(ContextDimension.Sector, "layer1").With(ContextDimension.Horizon, "weeks");

        // Act
        int shared = a.SharedDimensions(b);

        // Assert
        shared.ShouldBe(3);
        a.IsNeighbourOf(b).ShouldBeFalse();
    }

    [Fact]
    public void GivenTheSameDimensionTwice_WhenAContextIsBuilt_ThenItIsRejected()
    {
        // Act
        bool created = Context.TryCreate(
            [new(ContextDimension.Market, ["US"]), new(ContextDimension.Market, ["ASX"])],
            out _,
            out string? error);

        // Assert
        created.ShouldBeFalse();
        error.ShouldBe("The market dimension is listed twice; list each dimension once with all its tags.");
    }

    [Theory]
    [InlineData("has space")]
    [InlineData("")]
    [InlineData("<b>")]
    public void GivenAMalformedTag_WhenAContextIsBuilt_ThenItFailsWithAPlainSentence(string tag)
    {
        // Act
        bool created = Context.TryCreate(
            [new(ContextDimension.Sector, [tag])],
            out Context? context,
            out string? error);

        // Assert
        created.ShouldBeFalse();
        context.ShouldBeNull();
        error.ShouldNotBeNull().ShouldContain("sector");
        if (tag.Length > 0)
        {
            error.ShouldNotContain(tag);
        }

        Should.Throw<ArgumentException>(() => Context.Any.With(ContextDimension.Sector, tag));
    }
}
