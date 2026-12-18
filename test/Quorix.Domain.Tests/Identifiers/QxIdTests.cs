// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using CsCheck;
using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Tests.Identifiers;

public sealed class QxIdTests
{
    private static readonly Gen<long> Milliseconds = Gen.Long[0, QxId.MaxUnixMilliseconds];
    private static readonly Gen<ushort> Sequences = Gen.UShort;

    [Fact]
    public void GivenAnyId_WhenEncodedAndParsed_ThenItRoundTripsAt13Characters()
    {
        Gen.ULong.Sample(value =>
        {
            // Arrange
            QxId id = new(value);

            // Act
            string text = id.ToString();
            bool parsed = QxId.TryParse(text, out QxId back);

            // Assert
            text.Length.ShouldBe(QxId.EncodedLength);
            parsed.ShouldBeTrue();
            back.ShouldBe(id);
            QxId.Parse(text.ToLowerInvariant()).ShouldBe(id);
        });
    }

    [Fact]
    public void GivenAnyTwoCreationTimes_WhenIdsAreEncoded_ThenStringOrderEqualsCreationOrder()
    {
        Gen.Select(Milliseconds, Sequences, Milliseconds, Sequences).Sample((msA, seqA, msB, seqB) =>
        {
            // Arrange
            QxId a = QxId.Create(msA, seqA);
            QxId b = QxId.Create(msB, seqB);

            // Act
            int stringOrder = Math.Sign(string.CompareOrdinal(a.ToString(), b.ToString()));
            int creationOrder = Math.Sign(msA != msB ? msA.CompareTo(msB) : seqA.CompareTo(seqB));

            // Assert
            stringOrder.ShouldBe(creationOrder);
            Math.Sign(a.CompareTo(b)).ShouldBe(creationOrder);
            a.UnixMilliseconds.ShouldBe(msA);
            a.Sequence.ShouldBe(seqA);
        });
    }

    [Theory]
    [InlineData("")]
    [InlineData("0000000000000X")]
    [InlineData("000000000000")]
    [InlineData("G000000000000")]
    [InlineData("000000000000U")]
    [InlineData("00000000000-0")]
    public void GivenMalformedText_WhenParsed_ThenItIsRejected(string text)
    {
        // Act
        bool parsed = QxId.TryParse(text, out _);

        // Assert
        parsed.ShouldBeFalse();
        Should.Throw<FormatException>(() => QxId.Parse(text));
    }

    [Fact]
    public void GivenTheLargestValue_WhenEncoded_ThenTheFirstCharacterIsF()
    {
        // Act
        string text = new QxId(ulong.MaxValue).ToString();

        // Assert
        text.ShouldBe("FZZZZZZZZZZZZ");
    }

    [Fact]
    public void GivenATimeBeforeTheEpoch_WhenCreatingAnId_ThenItThrows()
    {
        Should.Throw<ArgumentOutOfRangeException>(() => QxId.Create(-1, 0));
    }

    [Fact]
    public void GivenATimestamp_WhenRangeBoundsAreTaken_ThenEveryIdAtThatTimeIsWithinThem()
    {
        // Arrange
        DateTimeOffset at = new(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);

        // Act
        QxId id = QxId.Create(at, 1234);

        // Assert
        id.ShouldBeGreaterThanOrEqualTo(QxId.MinAt(at));
        id.ShouldBeLessThanOrEqualTo(QxId.MaxAt(at));
        id.Timestamp.ShouldBe(at);
    }
}
