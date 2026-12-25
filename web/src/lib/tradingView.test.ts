import { describe, expect, it } from "vitest";
import { tradingViewChartUrl, tradingViewSymbol, tradingViewSymbolUrl } from "./tradingView";

describe("TradingView symbols", () => {
  it.each([
    ["ASX:MAD", "ASX:MAD"],
    ["NYSE:BRK.B", "NYSE:BRK.B"],
    ["ARCA:SPY", "AMEX:SPY"],
    ["XETRA:SAP", "XETR:SAP"],
    ["EPA:MC", "EURONEXT:MC"],
    ["STO:VOLV-B", "OMXSTO:VOLV_B"],
    ["HKEX:0700", "HKEX:700"],
    ["SZSE:000001", "SZSE:000001"],
  ])("names %s as %s", (listing, symbol) => {
    expect(tradingViewSymbol(listing)).toBe(symbol);
  });

  it.each(["CRYPTO:BTC-USD", "ECB:EUR-USD", "SOLANA:So11111111111111111111111111111111111111112", "XLON:VOD", "constructor:A", "MAD", "", 'ASX:MAD"}'])("has no chart for %s", (listing) => {
    expect(tradingViewSymbol(listing)).toBeNull();
  });

  it("puts the symbol only in the fragment and the path, encoded", () => {
    const url = new URL(tradingViewChartUrl("ASX:MAD"));
    expect(url.origin).toBe("https://www.tradingview-widget.com");
    expect(JSON.parse(decodeURIComponent(url.hash.slice(1)))).toMatchObject({ symbol: "ASX:MAD", allow_symbol_change: false });
    expect(tradingViewSymbolUrl("NYSE:BRK.B")).toBe("https://www.tradingview.com/symbols/NYSE-BRK.B/");
  });
});
