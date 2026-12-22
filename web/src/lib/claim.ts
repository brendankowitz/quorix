// The 13-character agent ID from the claim URL, or its ag_ reference, exactly as the API parses it (QxId.TryParse):
// Crockford base32 digits in either case (no I, L, O or U), the first 0-F so the value fits 64 bits.
const AGENT_ID = /^(?:ag_)?[0-9A-Fa-f][0-9A-HJKMNP-TV-Za-hjkmnp-tv-z]{12}$/;

/** The agent ID from the claim page's path segment, or null when it is not one. */
export function parseClaimAgentId(raw: string): string | null {
  // An agent ID has no characters that need percent-encoding, so a raw segment that is not one is not an ID.
  return AGENT_ID.test(raw) ? raw : null;
}
