// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Markets.Tests;

public sealed class OpenMarketsTests
{
    [Fact]
    public void GivenTheExchangeList_WhenRead_ThenEveryCodeIsAMarketCodeAndNoneIsAnotherExchangesIsoCode()
    {
        OpenMarkets.ExchangeCodes.ShouldBeUnique();
        foreach (string code in OpenMarkets.ExchangeCodes.Concat(TokenChains.Codes))
        {
            InstrumentRef.IsMarketCode(code).ShouldBeTrue(code);
            OpenMarkets.CodeForIso(code).ShouldBeNull(code);
            OpenMarkets.Find(code).ShouldNotBeNull().Code.ShouldBe(code);
            OpenMarkets.Find(code)!.Currency.ShouldNotBeNull().Length.ShouldBe(3, code);
        }
    }

    [Theory]
    [InlineData("XASX", "ASX")]
    [InlineData("XNGS", "NASDAQ")]
    [InlineData("AIMX", "LSE")]
    public void GivenAnIsoCodeOfAListedExchange_WhenLookedUp_ThenOnlyItsOwnCodeIsAMarket(string iso, string code)
    {
        OpenMarkets.Find(iso).ShouldBeNull();
        OpenMarkets.CodeForIso(iso).ShouldBe(code);
    }

    [Fact]
    public void GivenAnotherIsoCode_WhenLookedUp_ThenItIsOpenWithNoKnownCurrency()
    {
        OpenMarkets.Find("XBUL").ShouldNotBeNull().Currency.ShouldBeNull();
        OpenMarkets.CodeForIso("XBUL").ShouldBeNull();
    }

    [Fact]
    public void GivenTheOptionsExchangeOfTheGroupThatRunsBats_WhenLookedUp_ThenItIsNotTakenForBats()
    {
        // XCBO is Cboe's options exchange; Cboe BZX's own ISO code is BATS, the code listed here.
        OpenMarkets.CodeForIso("XCBO").ShouldBeNull();
        OpenMarkets.Find("BATS").ShouldNotBeNull().Name.ShouldBe("Cboe BZX");
    }

    [Fact]
    public void GivenEveryListedMarket_WhenItsCurrencyIsChecked_ThenItIsACurrentCurrency()
    {
        OpenMarket[] markets = [.. OpenMarkets.ExchangeCodes.Concat(TokenChains.Codes).Select(code => OpenMarkets.Find(code)!)];

        markets.ShouldAllBe(m => CurrencyCodes.IsCurrent(m.Currency));
    }

    [Fact]
    public void GivenEveryListedExchange_WhenASymbolIsSpelledWithEachSeparator_ThenTheSpellingsMeetInOneKeyOrAreAllRefused()
    {
        foreach (string code in OpenMarkets.ExchangeCodes)
        {
            InstrumentRef?[] keys = [.. ".-_/".Select(separator => InstrumentRef.TryParse($"{code}:AB{separator}C", out InstrumentRef key) ? key : (InstrumentRef?)null)];

            InstrumentRef? only = keys.Distinct().ShouldHaveSingleItem(code);
            if (only is { } canonical)
            {
                InstrumentRef.Create(code, canonical.Symbol).ShouldBe(canonical);
            }
        }
    }

    [Theory]
    [InlineData("CRYPTO")]
    [InlineData("ECB")]
    [InlineData("MOON")]
    [InlineData("XTOOLONG")]
    [InlineData("xasx")]
    [InlineData("")]
    [InlineData(null)]
    public void GivenAnyOtherCode_WhenLookedUp_ThenNothingCanBeProposedThere(string? code) => OpenMarkets.Find(code).ShouldBeNull();

    [Fact]
    public void GivenAMarketWithNoResolver_WhenAClaimIsDated_ThenItCoversThatDaysCloseAndNothingResolvesIt()
    {
        // Arrange
        IMarketResolver asx = OpenMarkets.Unresolved(OpenMarkets.Find("ASX")!);
        InstrumentRef bhp = InstrumentRef.Create("ASX", "BHP");

        // Act
        DateTimeOffset deadline = asx.DeadlineFor(new DateOnly(2026, 12, 18));

        // Assert: the close on 18 December is 16:10 in Sydney, 05:10 UTC.
        deadline.ShouldBe(new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero));
        asx.IsScored.ShouldBeFalse();
        foreach (string metric in (string[])[ClaimMetrics.Price, ClaimMetrics.Return, ClaimMetrics.Text])
        {
            asx.SupportsMetric(bhp, metric).ShouldBeTrue(metric);
            asx.OfficialSourceFor(bhp, metric).ShouldBeNull(metric);
        }

        asx.SupportsMetric(bhp, ClaimMetrics.ExcessReturn).ShouldBeFalse();
        asx.SupportsMetric(bhp, FundamentalsMetrics.Revenue).ShouldBeFalse();
    }
}
