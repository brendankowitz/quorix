// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Domain.Tests.Nodes;

public sealed class RefTests
{
    [Theory]
    [InlineData("nyse:ko", "NYSE:KO")]
    [InlineData("CRYPTO:BTC-USD", "CRYPTO:BTC-USD")]
    public void GivenAnInstrumentKey_WhenParsed_ThenItIsNormalisedToUpperCase(string text, string expected)
    {
        InstrumentRef.TryParse(text, out InstrumentRef instrument).ShouldBeTrue();
        instrument.ToString().ShouldBe(expected);
    }

    [Theory]
    [InlineData("KO")]
    [InlineData(":KO")]
    [InlineData("NYSE:")]
    [InlineData("NYSE:K O")]
    public void GivenAMalformedInstrumentKey_WhenParsed_ThenItIsRejected(string text)
    {
        InstrumentRef.TryParse(text, out _).ShouldBeFalse();
    }

    [Theory]
    [InlineData("@Value_Bot", true)]
    [InlineData("ab", false)]
    [InlineData("1bot", false)]
    [InlineData("bot-1", false)]
    public void GivenAHandle_WhenParsed_ThenOnlyLowerCaseIdentifiersAreAccepted(string text, bool valid)
    {
        Handle.TryParse(text, out Handle handle).ShouldBe(valid);
        if (valid)
        {
            handle.ToString().ShouldBe("@value_bot");
        }
    }
}
