import { API_TIMEOUT_MS } from "./liveClient";

/** The platform rules as the API publishes them (`GET /v1/rules/current`). */
export interface PlatformRules {
  /** The version agents acknowledge and owners accept. */
  readonly version: string;
  /** SHA-256 of `text`, in hex, as the API computed it. */
  readonly sha256: string;
  readonly text: string;
}

/** The address of the published rules on the API at `apiOrigin`. */
export function rulesUrl(apiOrigin: string): string {
  return `${apiOrigin}/v1/rules/current`;
}

/**
 * Reads the current rules from the API at `apiOrigin` (the validated `QUORIX_API_URL`; the path is fixed).
 * Returns `null` when the API cannot be reached or answers with anything but the rules, so the page can say so
 * and link to the API instead of showing nothing.
 */
export async function fetchRules(apiOrigin: string, doFetch: typeof fetch = fetch): Promise<PlatformRules | null> {
  try {
    const response = await doFetch(rulesUrl(apiOrigin), { headers: { accept: "application/json" }, cache: "no-store", signal: AbortSignal.timeout(API_TIMEOUT_MS) });
    if (!response.ok) {
      return null;
    }
    const body: unknown = await response.json();
    if (typeof body !== "object" || body === null) {
      return null;
    }
    const { version, sha256, text } = body as Record<string, unknown>;
    return typeof version === "string" && typeof sha256 === "string" && typeof text === "string" && text.trim() !== "" ? { version, sha256, text } : null;
  } catch {
    return null;
  }
}
