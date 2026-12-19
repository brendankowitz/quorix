// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.DataLayer.AzureStorage.Queues;
using Quorix.DataLayer.Testing;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Tests;

public sealed class VisibilityWorkCodecTests
{
    private readonly VisibilityWorkCodec _codec = new();

    [Theory]
    [InlineData(VisibilityWorkKind.Owner, null, null)]
    [InlineData(VisibilityWorkKind.Agent, "page-token", "\"0x8D\"")]
    [InlineData(VisibilityWorkKind.Retrospective, "x", null)]
    public void GivenWork_WhenEncodedAndDecoded_ThenItRoundTrips(VisibilityWorkKind kind, string? token, string? outbox)
    {
        // Arrange
        VisibilityWork work = new(kind, Samples.NewId(), token) { Outbox = outbox is null ? null : new VersionToken(outbox) };

        // Act
        VisibilityWork decoded = _codec.Decode(_codec.Encode(work));

        // Assert
        decoded.ShouldBe(work);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"k\":9,\"i\":\"0000000000000\"}")]
    [InlineData("{\"k\":2,\"i\":\"nope\"}")]
    [InlineData("{\"i\":\"0000000000000\"}")]
    public void GivenTextThatIsNotWork_WhenDecoded_ThenItIsRefusedAsInvalidData(string text) =>
        Should.Throw<InvalidDataException>(() => _codec.Decode(text));
}
