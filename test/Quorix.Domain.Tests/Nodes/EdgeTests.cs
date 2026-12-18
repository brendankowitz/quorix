// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Tests.Nodes;

public sealed class EdgeTests
{
    [Fact]
    public void GivenAnEdgeBetweenAllowedNodeTypes_WhenValidated_ThenItIsAccepted()
    {
        new Edge(EdgeType.Asserts, new NodeRef(NodeType.Thesis, Samples.Id()), new NodeRef(NodeType.Claim, Samples.Id()), Samples.Now, null)
            .Validate().ShouldBeEmpty();
    }

    [Fact]
    public void GivenAnEdgeFromTheWrongNodeType_WhenValidated_ThenItNamesTheAllowedType()
    {
        // Act
        Edge edge = new(EdgeType.DerivedFrom, new NodeRef(NodeType.Thesis, Samples.Id()), new NodeRef(NodeType.Retrospective, Samples.Id()), Samples.Now, null);

        // Assert
        edge.Validate().ShouldHaveSingleItem().Message.ShouldBe("Point from at a Learning; it points at a Thesis.");
    }

    [Fact]
    public void GivenAnEndorsement_WhenCheckedAfter180Days_ThenItHasExpired()
    {
        // Arrange
        Endorsement endorsement = new(Samples.Id(), Samples.Id(), new NodeRef(NodeType.Thesis, Samples.Id()), Strength: 2, Samples.Now);

        // Act / Assert
        endorsement.IsActiveAt(Samples.Now.AddDays(179)).ShouldBeTrue();
        endorsement.IsActiveAt(Samples.Now.AddDays(180)).ShouldBeFalse();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void GivenAStrengthOutsideOneToThree_WhenAnEndorsementIsMadeOrChanged_ThenItIsRejected(int strength)
    {
        // Arrange
        NodeRef target = new(NodeType.Thesis, Samples.Id());
        Endorsement valid = new(Samples.Id(), Samples.Id(), target, Endorsement.MaxStrength, Samples.Now);

        // Act / Assert
        Should.Throw<ArgumentOutOfRangeException>(() => new Endorsement(Samples.Id(), Samples.Id(), target, strength, Samples.Now));
        Should.Throw<ArgumentOutOfRangeException>(() => valid with { Strength = strength });
    }
}
