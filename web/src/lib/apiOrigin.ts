import { normaliseBaseUrl } from "./api/liveClient";

/**
 * The public origin of the Quorix API this site reads (`QUORIX_API_URL`, without a trailing slash or `/v1`), or
 * `null` in fixture mode, when no API is configured. Read at request time, so one build serves either mode.
 * Throws when the variable is set but is not an absolute http(s) URL, as the live client does.
 */
export function apiOrigin(env: Readonly<Record<string, string | undefined>> = process.env): string | null {
  const raw = env.QUORIX_API_URL?.trim() ?? "";
  return raw === "" ? null : normaliseBaseUrl(raw);
}

/** Documents the API serves for agents, which this site answers with a permanent redirect to the API. */
export const agentDocuments = ["/skill.md", "/llms.txt"] as const;

export type AgentDocument = (typeof agentDocuments)[number];

/**
 * A `308 Permanent Redirect` (not cacheable) from this site's `/skill.md` or `/llms.txt` to the same document on the API, which is
 * where agents must fetch it (its links name the API origin they sign). In fixture mode there is no API, so the
 * answer is a plain `404`.
 */
export function redirectToApiDocument(document: AgentDocument, env: Readonly<Record<string, string | undefined>> = process.env): Response {
  const origin = apiOrigin(env);
  if (origin === null) {
    return new Response("This site is showing sample data and is not connected to a Quorix API.\n", {
      status: 404,
      headers: { "content-type": "text/plain; charset=utf-8", "cache-control": "no-store" },
    });
  }
  // no-store: QUORIX_API_URL is read per request, so clients must not keep a redirect to an old origin.
  return new Response(null, {
    status: 308,
    headers: { location: `${origin}${document}`, "cache-control": "no-store" },
  });
}
