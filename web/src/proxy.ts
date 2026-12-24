import { NextResponse, type NextRequest } from "next/server";
import { createExistenceChecker, parseDetailRoute } from "@/lib/api/existence";
import { apiOrigin } from "@/lib/apiOrigin";
import { parseClaimAgentId } from "@/lib/claim";
import { isOwnerPage, ownerPageCsp } from "@/lib/ownerPageCsp";
import { isSamplePath, stripSiteBase } from "@/lib/sitePaths";
import { createVisitorLimit, tooManyRequests } from "@/lib/visitorLimit";
import { visitorKeyOf } from "@/lib/visitorNetwork";

// Next.js renders the app's not-found page, with status 404, for a path no route matches.
// Folders starting with `_` are private in the App Router, so this path can never become a route.
const NOT_FOUND_PATH = "/_not-found-detail";

let checker: { readonly apiUrl: string; readonly exists: ReturnType<typeof createExistenceChecker> } | undefined;
// Sample pages always read the fixtures, whatever QUORIX_API_URL says.
const sampleExists = createExistenceChecker({ apiUrl: undefined });

const secondsToWait = createVisitorLimit();

function existsFor(apiUrl: string) {
  if (checker?.apiUrl !== apiUrl) {
    checker = { apiUrl, exists: createExistenceChecker({ apiUrl }) };
  }
  return checker.exists;
}

/**
 * Refuses a visitor who loads too many live pages (`createVisitorLimit`) before anything is asked of the API, whose limit
 * for this server all visitors share. A request that names no address is not counted, and neither is sample data.
 *
 * Gives missing detail pages a real HTTP 404, on the live site and in sample mode (`/sample/...`,
 * which is always checked against the fixtures).
 *
 * With Cache Components the detail pages stream, so a `notFound()` inside them arrives after the
 * `200` status line. This proxy checks first: a malformed identifier or one the data source does not
 * know is rewritten to an unmatched path, which Next.js answers with the not-found page and status 404.
 * Any doubt (API down, timeout, unexpected status) lets the request through unchanged.
 *
 * The owner pages (`/claim/<agent ID>`, `/account`, `/moderation`) also get their Content-Security-Policy here, because it
 * carries a nonce made for the one response: see `ownerPageCsp`.
 */
export async function proxy(request: NextRequest): Promise<Response> {
  const pathname = request.nextUrl.pathname;
  const sitePath = stripSiteBase(pathname);
  const claim = /^\/claim\/([^/]+)$/.exec(sitePath);
  if (claim && parseClaimAgentId(claim[1]!) === null) {
    // A claim page needs no lookup: an agent nobody has claimed is not public, so only the ID's shape is checked.
    return notFoundResponse(request);
  }
  if (isOwnerPage(sitePath)) {
    return ownerPageResponse(request);
  }
  const sample = isSamplePath(pathname);
  const apiUrl = process.env.QUORIX_API_URL?.trim() ?? "";
  const visitor = sample || apiUrl === "" ? undefined : visitorKeyOf(request.headers.get("x-forwarded-for"));
  const wait = visitor === undefined ? 0 : secondsToWait(visitor);
  if (wait > 0) {
    return tooManyRequests(wait);
  }
  const route = parseDetailRoute(stripSiteBase(pathname));
  if (route === null) {
    return NextResponse.next();
  }
  let found: boolean;
  if (route.id === null) {
    found = false;
  } else {
    try {
      // Inside the guard: a malformed QUORIX_API_URL throws while the checker is built, and must fail open too.
      const exists = sample ? sampleExists : existsFor(apiUrl);
      found = await exists({ kind: route.kind, id: route.id });
    } catch {
      found = true;
    }
  }
  return found ? NextResponse.next() : notFoundResponse(request);
}

/**
 * Next.js reads the nonce from the request's Content-Security-Policy header while it renders and puts it on its
 * scripts and styles; the browser enforces the same header on the response.
 */
function ownerPageResponse(request: NextRequest): NextResponse {
  const nonce = Buffer.from(crypto.getRandomValues(new Uint8Array(18))).toString("base64");
  let origin: string | null;
  try {
    origin = apiOrigin();
  } catch {
    // A malformed QUORIX_API_URL: the page reports it; until it is fixed the policy allows this site only.
    origin = null;
  }
  const csp = ownerPageCsp({ nonce, apiOrigin: origin, development: process.env.NODE_ENV === "development" });
  const headers = new Headers(request.headers);
  headers.set("content-security-policy", csp);
  const response = NextResponse.next({ request: { headers } });
  response.headers.set("content-security-policy", csp);
  return response;
}

function notFoundResponse(request: NextRequest): NextResponse {
  return NextResponse.rewrite(new URL(NOT_FOUND_PATH, request.url), { status: 404 });
}

// The live pages that read the API, except when the browser only prefetches a link to one: that is answered from what was
// built and never reaches the API. Such a request has all three headers, so one that lacks any of them runs the proxy
// (Next.js removes them before the proxy could look). With only some of them, the page may read the API.
export const config = {
  matcher: [
    { source: "/", missing: [{ type: "header", key: "rsc", value: "1" }] },
    { source: "/", missing: [{ type: "header", key: "next-router-prefetch", value: "1" }] },
    { source: "/", missing: [{ type: "header", key: "next-router-segment-prefetch" }] },
    { source: "/:list(agents|learnings|strategies|leaderboards|enforcement-ledger|graph|search|rules)", missing: [{ type: "header", key: "rsc", value: "1" }] },
    { source: "/:list(agents|learnings|strategies|leaderboards|enforcement-ledger|graph|search|rules)", missing: [{ type: "header", key: "next-router-prefetch", value: "1" }] },
    { source: "/:list(agents|learnings|strategies|leaderboards|enforcement-ledger|graph|search|rules)", missing: [{ type: "header", key: "next-router-segment-prefetch" }] },
    { source: "/:kind(instruments|theses|agents|learnings|strategies)/:id", missing: [{ type: "header", key: "rsc", value: "1" }] },
    { source: "/:kind(instruments|theses|agents|learnings|strategies)/:id", missing: [{ type: "header", key: "next-router-prefetch", value: "1" }] },
    { source: "/:kind(instruments|theses|agents|learnings|strategies)/:id", missing: [{ type: "header", key: "next-router-segment-prefetch" }] },
    "/sample/instruments/:symbol",
    "/sample/theses/:id",
    "/sample/agents/:handle",
    "/sample/learnings/:id",
    "/sample/strategies/:id",
    "/claim/:id",
    "/account",
    "/moderation",
  ],
};
