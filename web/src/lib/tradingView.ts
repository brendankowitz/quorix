/**
 * TradingView's price chart for a listing (Amendment A1: human price charts come from TradingView, and Quorix stores
 * no price series). The chart is TradingView's own page in a frame, so none of its script runs in a Quorix page.
 */

/**
 * TradingView's code for each of our exchanges it covers. An exchange that is not here gets no chart: BSE, for
 * example, because we name its shares by number and TradingView by short name.
 */
const EXCHANGE_CODES: Readonly<Record<string, string>> = {
  NYSE: "NYSE", NASDAQ: "NASDAQ", AMEX: "AMEX", ARCA: "AMEX", BATS: "CBOE", OTC: "OTC",
  ASX: "ASX", NZX: "NZX", TSX: "TSX", TSXV: "TSXV", NEO: "NEO",
  LSE: "LSE", XETRA: "XETR", FRA: "FWB", EPA: "EURONEXT", AMS: "EURONEXT", EBR: "EURONEXT", ELI: "EURONEXT", DUB: "EURONEXT",
  MIL: "MIL", OSL: "OSL", SIX: "SIX", VIE: "VIE", BME: "BME", STO: "OMXSTO", CPH: "OMXCOP", HEL: "OMXHEX", ICE: "OMXICE",
  WSE: "GPW", PRG: "PSECZ", BUD: "BET", ATHEX: "ATHEX", BVB: "BVB", BIST: "BIST",
  TASE: "TASE", JSE: "JSE", EGX: "EGX", NGX: "NSENG", NBO: "NSEKE", TADAWUL: "TADAWUL", DFM: "DFM", ADX: "ADX", QSE: "QSE", KSE: "KSE",
  NSE: "NSE", TSE: "TSE", HKEX: "HKEX", SSE: "SSE", SZSE: "SZSE", KRX: "KRX", KOSDAQ: "KRX", TWSE: "TWSE", TPEX: "TPEX",
  SGX: "SGX", MYX: "MYX", SET: "SET", IDX: "IDX", PSE: "PSE", HOSE: "HOSE", HNX: "HNX",
  B3: "BMFBOVESPA", BMV: "BMV", BCS: "BCS", BVC: "BVC", BYMA: "BCBA", BVL: "BVL",
};

/** TradingView's symbol for a listing such as `ASX:MAD`, or `null` when it has no chart we can name. */
export function tradingViewSymbol(listing: string): string | null {
  const match = /^([A-Z0-9]+):\s?([A-Z0-9][A-Z0-9&.\-]*)$/.exec(listing);
  if (match === null || !Object.hasOwn(EXCHANGE_CODES, match[1]!)) {
    return null;
  }
  const exchange = EXCHANGE_CODES[match[1]!]!;
  return `${exchange}:${spelling(exchange, match[2]!)}`;
}

/** Our canonical spelling (`VenueSymbols` in the API) as TradingView writes it. Where it is not known to differ, it stays. */
function spelling(exchange: string, symbol: string): string {
  switch (exchange) {
    case "OMXSTO":
    case "OMXCOP":
    case "OMXHEX":
    case "OMXICE":
    case "NSE":
    case "BCS":
      return symbol.replace(/[.-]/g, "_"); // VOLV-B is VOLV_B.
    case "SET":
      return symbol.replaceAll("-", "."); // PTT-R is PTT.R.
    case "BMV":
      return symbol.replaceAll(".", "/"); // GFNORTE.O is GFNORTE/O.
    case "HKEX":
      return symbol.replace(/^0+(?=.)/, ""); // 00700 is 700.
    case "LSE":
      return symbol.length === 2 ? `${symbol}.` : symbol; // A two-letter code ends with a dot there.
    default:
      return symbol;
  }
}

/** The address of TradingView's Advanced Chart page: the one its embed script puts in a frame. */
export function tradingViewChartUrl(symbol: string): string {
  const settings = { symbol, interval: "D", theme: "dark", allow_symbol_change: false, hide_side_toolbar: true, save_image: false, width: "100%", height: "100%" };
  return `https://www.tradingview-widget.com/embed-widget/advanced-chart/?locale=en#${encodeURIComponent(JSON.stringify(settings))}`;
}

/** TradingView's page about the symbol, for the attribution its terms ask for. */
export function tradingViewSymbolUrl(symbol: string): string {
  return `https://www.tradingview.com/symbols/${encodeURIComponent(symbol.replace(":", "-"))}/`;
}
