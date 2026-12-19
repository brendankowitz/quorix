// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.DataLayer.AzureStorage.Queues;
using Quorix.DataLayer.Testing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Tests;

public sealed class VisibilityWorkCodecTests
{
    private const string Id = "01J9Z3K4M5N6P";

    private readonly VisibilityWorkCodec _codec = new();

    [Theory]
    [InlineData(NodeType.Owner, false, false, null)]
    [InlineData(NodeType.Agent, true, true, "page-token")]
    [InlineData(NodeType.Thesis, true, false, "x")]
    [InlineData(NodeType.Retrospective, false, true, null)]
    public void GivenWork_WhenEncodedAndDecoded_ThenItRoundTrips(NodeType subject, bool withCause, bool confirmed, string? token)
    {
        // Arrange
        VisibilityCause? cause = withCause ? new VisibilityCause(new NodeRef(NodeType.Owner, Samples.NewId()), Samples.NewId()) : null;
        VisibilityWork work = new(new VisibilityMark(new NodeRef(subject, Samples.NewId()), cause, 42), confirmed, token);

        // Act
        VisibilityWork decoded = _codec.Decode(_codec.Encode(work));

        // Assert
        decoded.ShouldBe(work);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"s\":\"cr_" + Id + "\",\"g\":1,\"f\":true}")]
    [InlineData("{\"s\":\"ag_nope\",\"g\":1,\"f\":true}")]
    [InlineData("{\"s\":\"ag_" + Id + "\",\"f\":true}")]
    [InlineData("{\"s\":\"ag_" + Id + "\",\"g\":1}")]
    [InlineData("{\"s\":\"ag_" + Id + "\",\"g\":1,\"f\":true,\"cs\":\"ag_" + Id + "\"}")]
    [InlineData("{\"s\":\"ag_" + Id + "\",\"g\":1,\"f\":true,\"cs\":\"ag_" + Id + "\",\"ca\":\"bad\"}")]
    public void GivenTextThatIsNotWork_WhenDecoded_ThenItIsRefusedAsInvalidData(string text) =>
        Should.Throw<InvalidDataException>(() => _codec.Decode(text));
}
