// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Domain.Tests.Nodes;

public sealed class VenueSymbolsTests
{
    [Theory]
    [InlineData("NYSE:BRK.B", "NYSE:BRK.B", "NYSE:BRK-B", "NYSE:BRK/B", "NYSE:BRK_B", "nyse:brk-b")]
    [InlineData("LSE:RR", "LSE:RR.", "LSE:RR", "lse:rr.")]
    [InlineData("LSE:BT.A", "LSE:BT.A", "LSE:BT-A")]
    [InlineData("TSX:BIP.PR.A", "TSX:BIP.PR.A", "TSX:BIP-PR-A")]
    [InlineData("NSE:BAJAJ-AUTO", "NSE:BAJAJ-AUTO", "NSE:BAJAJ.AUTO", "NSE:BAJAJ_AUTO")]
    [InlineData("NSE:M&M", "NSE:M&M", "nse:m&m")]
    [InlineData("STO:VOLV-B", "STO:VOLV-B", "STO:VOLV_B", "STO:VOLV.B", "STO:VOLV B")]
    [InlineData("STO:VOLCAR-B", "STO:VOLCAR B", "sto:Volcar b")]
    [InlineData("CPH:BOOZT-DKK", "CPH:BOOZT DKK")]
    [InlineData("BMV:GFNORTE.O", "BMV:GFNORTE O", "BMV:GFNORTE-O")]
    [InlineData("BMV:WALMEX", "BMV:WALMEX *", "BMV:WALMEX*")]
    [InlineData("BCS:COLO-COLO", "BCS:COLO COLO")]
    [InlineData("BCS:SM-CHILE-B", "BCS:SM-CHILE B")]
    [InlineData("BIST:EREGL", "BIST:EREGL.E", "BIST:EREGL-E", "BIST:EREGL_E", "BIST:EREGL/E", "bist:eregl.e")]
    [InlineData("NYSE:TPC", "NYSE:TPC", "nyse:tpc")]
    [InlineData("CPH:NOVO-B", "CPH:NOVO-B", "CPH:NOVO_B")]
    [InlineData("SET:PTT-R", "SET:PTT-R", "SET:PTT.R")]
    [InlineData("BCS:SQM-B", "BCS:SQM-B", "BCS:SQM.B")]
    [InlineData("HKEX:00700", "HKEX:700", "HKEX:0700", "HKEX:00700")]
    [InlineData("HKEX:80700", "HKEX:80700")]
    [InlineData("SZSE:000001", "SZSE:000001", "SZSE:1")]
    [InlineData("SSE:600519", "SSE:600519")]
    [InlineData("KRX:005930", "KRX:005930", "KRX:5930")]
    [InlineData("KRX:0126Z0", "KRX:0126Z0")]
    [InlineData("BSE:500325", "BSE:500325")]
    [InlineData("TSE:130A", "TSE:130A")]
    [InlineData("TWSE:0050", "TWSE:0050")]
    [InlineData("XBUL:SFA", "XBUL:SFA")]
    [InlineData("CRYPTO:BTC-USD", "CRYPTO:BTC-USD", "CRYPTO:BTC/USD")]
    [InlineData("ECB:EUR-USD", "ECB:EUR-USD", "ECB:EUR/USD")]
    [InlineData("FX:EUR/USD", "FX:EUR/USD", "FX:EUR-USD")]
    public void GivenASymbolInEverySpellingPeopleUse_WhenParsed_ThenAllAreTheOneKey(string canonical, params string[] spellings)
    {
        foreach (string spelling in spellings.Append(canonical))
        {
            InstrumentRef.TryParse(spelling, out InstrumentRef instrument).ShouldBeTrue(spelling);
            instrument.ToString().ShouldBe(canonical, spelling);
        }
    }

    [Theory]
    [InlineData("HKEX:00700", "00700", "0700", "700")]
    [InlineData("SZSE:000001", "000001", "00001", "0001", "001", "01", "1")]
    [InlineData("SZSE:000000", "000000", "00000", "0000", "000", "00", "0")]
    [InlineData("SSE:600519", "600519")]
    [InlineData("KRX:0126Z0", "0126Z0")]
    [InlineData("TWSE:0050", "0050")]
    [InlineData("NYSE:BRK.B", "BRK.B")]
    public void GivenASymbol_WhenItsSpellingsAreListed_ThenEachIsReadAsTheSameKey(string canonical, params string[] spellings)
    {
        InstrumentRef.TryParse(canonical, out InstrumentRef instrument).ShouldBeTrue();

        VenueSymbols.Spellings(instrument).ShouldBe(spellings);
        spellings.ShouldAllBe(s => InstrumentRef.Create(instrument.Market, s) == instrument);
    }

    [Fact]
    public void GivenAnySpellingAMarketTakes_WhenItsKeyIsParsedAgain_ThenItIsTheSameKey()
    {
        string[] markets = ["NYSE", "LSE", "BIST", "BMV", "BCS", "STO", "CPH", "HEL", "NSE", "SET", "IDX", "FX", "CRYPTO", "ECB", "HKEX", "KRX", "TSE", "ASX", "XBUL"];
        string[] parts = ["A", "E", "1", "A.E", "E.E", "A E", "A-", "A.", "A*", "A *", "A.E.", "A.E *", "A-E-E", "700", "0126Z0"];
        string[] joints = ["", ".", "-", "_", "/", " "];
        int accepted = 0;
        foreach (string market in markets)
        {
            foreach (string text in parts.SelectMany(left => joints.SelectMany(joint => parts.Select(right => $"{market}:{left}{joint}{right}"))))
            {
                if (InstrumentRef.TryParse(text, out InstrumentRef first))
                {
                    accepted++;
                    InstrumentRef.TryParse(first.ToString(), out InstrumentRef again).ShouldBeTrue(text);
                    again.ShouldBe(first, text);
                }
            }
        }

        accepted.ShouldBeGreaterThan(1000);
    }

    [Theory]
    [InlineData("NYSE:BRK..B")]
    [InlineData("NYSE:BRK.-B")]
    [InlineData("NYSE:.B")]
    [InlineData("NYSE:B.")]
    [InlineData("NYSE:-")]
    [InlineData("NYSE:&A")]
    [InlineData("LSE:.")]
    [InlineData("NYSE:TpC")]
    [InlineData("NYSE:ABRpD")]
    [InlineData("AMEX:XYZw")]
    [InlineData("NASDAQ:XYZr")]
    [InlineData("OTC:XyZ")]
    [InlineData("NYSE:BRK B")]
    [InlineData("NYSE:ABR$D")]
    [InlineData("STO:VOLV  B")]
    [InlineData("STO:VOLV B ")]
    [InlineData("STO: VOLV")]
    [InlineData("BMV:*")]
    [InlineData("BMV: *")]
    [InlineData("BMV:WALMEX  *")]
    [InlineData("NYSE:WALMEX*")]
    [InlineData("BIST:.E")]
    [InlineData("BIST:EREGL.E.E")]
    [InlineData("LSE:RR..")]
    [InlineData("LSE:RR-")]
    [InlineData("HKEX:TENCENT")]
    [InlineData("HKEX:HSBCX")]
    [InlineData("HKEX:123456")]
    [InlineData("HKEX:07-00")]
    [InlineData("BSE:RELIANCE")]
    [InlineData("BSE:INFYS6")]
    [InlineData("KRX:12A")]
    [InlineData("NYSE:A%2FB")]
    [InlineData("NYSE:ABCDEFGHIJKLMNOPQRSTUVWXYZ1234567")]
    public void GivenSomethingThatIsNoSymbolOnItsMarket_WhenParsed_ThenItIsRefused(string text) =>
        InstrumentRef.TryParse(text, out _).ShouldBeFalse();
}
