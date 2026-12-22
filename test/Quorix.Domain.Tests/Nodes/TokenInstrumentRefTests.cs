// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Domain.Tests.Nodes;

public sealed class TokenInstrumentRefTests
{
    private const string Mixed = "0xA0b86991c6218b36c1d19D4a2e9Eb0cE3606eB48";

    [Theory]
    [InlineData("ETHEREUM:" + Mixed)]
    [InlineData("ethereum:0XA0B86991C6218B36C1D19D4A2E9EB0CE3606EB48")]
    [InlineData("ETHEREUM:0xa0b86991c6218b36c1d19d4a2e9eb0ce3606eb48")]
    public void GivenAnEvmAddressInAnyLetterCase_WhenParsed_ThenItIsOneInstrument(string text)
    {
        InstrumentRef.TryParse(text, out InstrumentRef parsed).ShouldBeTrue();

        parsed.ToString().ShouldBe("ETHEREUM:0xa0b86991c6218b36c1d19d4a2e9eb0ce3606eb48");
        InstrumentRef.TryParse(parsed.ToString(), out InstrumentRef again).ShouldBeTrue();
        again.ShouldBe(parsed);
    }

    [Theory]
    [InlineData("So11111111111111111111111111111111111111112")]
    [InlineData("EPjFWdd5AufqSSqeM2qN1xzybapC8G4wEGGkZwyTDt1v")]
    [InlineData("11111111111111111111111111111111")]
    public void GivenASolanaMint_WhenParsed_ThenItsLetterCaseIsKept(string address)
    {
        InstrumentRef.TryParse("solana:" + address, out InstrumentRef parsed).ShouldBeTrue();

        parsed.ToString().ShouldBe("SOLANA:" + address);
    }

    [Theory]
    [InlineData("ETHEREUM:ETH")]
    [InlineData("SOLANA:SOL")]
    [InlineData("ETHEREUM:0xa0b86991c6218b36c1d19d4a2e9eb0ce3606eb4")]
    [InlineData("ETHEREUM:0xa0b86991c6218b36c1d19d4a2e9eb0ce3606eb4g")]
    [InlineData("ETHEREUM:a0b86991c6218b36c1d19d4a2e9eb0ce3606eb4800")]
    [InlineData("ETHEREUM:EPjFWdd5AufqSSqeM2qN1xzybapC8G4wEGGkZwyTDt1v")]
    [InlineData("SOLANA:" + Mixed)]
    [InlineData("SOLANA:EPjFWdd5AufqSSqeM2qN1xzybapC8G4wEGGkZwyTDt0v")]
    [InlineData("SOLANA:111111111111111111111111111111111")]
    [InlineData("SOLANA:zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")]
    public void GivenATickerOrMalformedAddressOnAChain_WhenParsed_ThenItIsRefused(string text) =>
        InstrumentRef.TryParse(text, out _).ShouldBeFalse();

    [Theory]
    [InlineData("NY\u017FE:KO")]
    [InlineData("NYSE:\u212AO")]
    [InlineData("NYSE:K\u200BO")]
    public void GivenALetterThatOnlyLooksOrUpperCasesLikeAscii_WhenParsed_ThenItIsRefused(string text) =>
        InstrumentRef.TryParse(text, out _).ShouldBeFalse();

    [Theory]
    [InlineData("BHP", true)]
    [InlineData("BRK.B", true)]
    [InlineData("7203", true)]
    [InlineData("BRK-B", false)]
    [InlineData("BRK/B", false)]
    [InlineData("BRK_B", false)]
    [InlineData("BRK..B", false)]
    [InlineData(".B", false)]
    [InlineData("B.", false)]
    [InlineData("bhp", false)]
    [InlineData("", false)]
    [InlineData("ABCDEFGHIJKLMNOP", false)]
    public void GivenASymbol_WhenCheckedForAProposal_ThenOnlyOneSpellingPasses(string symbol, bool accepted) =>
        ProposedInstrument.IsSecuritySymbol(symbol).ShouldBe(accepted);
}
