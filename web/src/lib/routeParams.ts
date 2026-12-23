/** Longest identifier accepted in a page URL (symbols, thesis and learning ids, agent handles). */
export const MAX_ROUTE_ID_LENGTH = 64;

// Letters, digits and the separators real identifiers use: `th_7Q3k`, `EUR/USD`, `BRK.B`, `NSE:M&M`.
const ROUTE_ID = /^[A-Za-z0-9][A-Za-z0-9._\-/:&]*$/;

// Some exchanges also write a space or a star in a symbol: `STO:VOLV B`, `BMV:WALMEX *`.
const ROUTE_SYMBOL = /^[A-Za-z0-9][A-Za-z0-9._\-/:& *]*$/;

/**
 * Decodes one dynamic route segment and checks it is a plausible identifier. Returns `null` for
 * malformed percent-encoding, overlong values or unexpected characters, so callers answer "not
 * found" instead of throwing (a `URIError` would otherwise surface as a 500) or passing arbitrary
 * text on to the API and the cache keys.
 */
export function safeDecode(raw: string): string | null {
  return decode(raw, ROUTE_ID);
}

/** As `safeDecode`, for an instrument's symbol in any spelling its exchange uses. */
export function safeDecodeSymbol(raw: string): string | null {
  return decode(raw, ROUTE_SYMBOL);
}

function decode(raw: string, allowed: RegExp): string | null {
  if (raw.length > MAX_ROUTE_ID_LENGTH * 3) {
    return null;
  }
  let value: string;
  try {
    value = decodeURIComponent(raw);
  } catch {
    return null;
  }
  return value.length <= MAX_ROUTE_ID_LENGTH && allowed.test(value) ? value : null;
}

/** An agent handle from the URL, with or without its leading `@` (`/agents/@ledgerfox`). */
export function safeDecodeHandle(raw: string): string | null {
  return safeDecode(raw.replace(/^(?:@|%40)/i, ""));
}
