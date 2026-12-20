import { NextResponse, type NextRequest } from "next/server";
import { createExistenceChecker, parseDetailRoute } from "@/lib/api/existence";
import { parseClaimAgentId } from "@/lib/claim";
import { isSamplePath, stripSiteBase } from "@/lib/sitePaths";

// Next.js renders the app's not-found page, with status 404, for a path no route matches.
// Folders starting with `_` are private in the App Router, so this path can never become a route.
const NOT_FOUND_PATH = "/_not-found-detail";

let checker: { readonly apiUrl: string; readonly exists: ReturnType<typeof createExistenceChecker> } | undefined;
// Sample pages always read the fixtures, whatever QUORIX_API_URL says.
const sampleExists = createExistenceChecker({ apiUrl: undefined });

function existsFor(apiUrl: string) {
  if (checker?.apiUrl !== apiUrl) {
    checker = { apiUrl, exists: createExistenceChecker({ apiUrl }) };
  }
  return checker.exists;
}

/**
 * Gives missing detail pages a real HTTP 404, on the live site and in sample mode (`/sample/...`,
 * which is always checked against the fixtures).
 *
 * With Cache Components the detail pages stream, so a `notFound()` inside them arrives after the
 * `200` status line. This proxy checks first: a malformed identifier or one the data source does not
 * know is rewritten to an unmatched path, which Next.js answers with the not-found page and status 404.
 * Any doubt (API down, timeout, unexpected status) lets the request through unchanged.
 */
export async function proxy(request: NextRequest): Promise<NextResponse> {
  const pathname = request.nextUrl.pathname;
  const claim = /^\/claim\/([^/]+)$/.exec(stripSiteBase(pathname));
  if (claim) {
    // A claim page needs no lookup: an agent nobody has claimed is not public, so only the ID's shape is checked.
    return parseClaimAgentId(claim[1]!) === null ? notFoundResponse(request) : NextResponse.next();
  }
  const sample = isSamplePath(pathname);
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
      const exists = sample ? sampleExists : existsFor(process.env.QUORIX_API_URL?.trim() ?? "");
      found = await exists({ kind: route.kind, id: route.id });
    } catch {
      found = true;
    }
  }
  return found ? NextResponse.next() : notFoundResponse(request);
}

function notFoundResponse(request: NextRequest): NextResponse {
  return NextResponse.rewrite(new URL(NOT_FOUND_PATH, request.url), { status: 404 });
}

export const config = {
  matcher: [
    "/instruments/:symbol",
    "/theses/:id",
    "/agents/:handle",
    "/learnings/:id",
    "/sample/instruments/:symbol",
    "/sample/theses/:id",
    "/sample/agents/:handle",
    "/sample/learnings/:id",
    "/claim/:id",
  ],
};
