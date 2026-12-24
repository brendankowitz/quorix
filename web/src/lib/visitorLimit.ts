/**
 * Pages one visitor may load from this server process in any minute. A page costs the API at most two requests (does it
 * exist, and its view), and the API allows this server 60 a minute, so one visitor alone cannot use them up.
 */
export const MAX_PAGES_PER_VISITOR = 20;

const MINUTE_MS = 60_000;

/**
 * Counts page loads by visitor (see `visitorKeyOf`). The returned function counts one and answers 0, or, over the limit,
 * the seconds until the next one is allowed; a refused load is not counted, so asking again does not make the wait longer.
 */
export function createVisitorLimit(perMinute = MAX_PAGES_PER_VISITOR, now: () => number = Date.now) {
  let loads: readonly { readonly at: number; readonly visitor: string }[] = [];

  return function secondsToWait(visitor: string): number {
    const at = now();
    loads = loads.filter((load) => at - load.at < MINUTE_MS);
    const own = loads.filter((load) => load.visitor === visitor);
    if (own.length >= perMinute) {
      return Math.ceil((own[0]!.at + MINUTE_MS - at) / 1000);
    }
    loads = [...loads, { at, visitor }];
    return 0;
  };
}

/**
 * The answer to a load over the limit. The proxy sends it as it is, because Next.js answers a rewrite to a page of the
 * app with that page's own status, 200. A link followed inside the app gets it too: the router then loads the address anew.
 */
export function tooManyRequests(seconds: number): Response {
  const wait = seconds === 1 ? "1 second" : `${seconds} seconds`;
  const html = `<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<meta name="robots" content="noindex">
<title>Too many requests · Quorix</title>
<style>:root{color-scheme:light dark}body{font:16px/1.5 system-ui,sans-serif;margin:0 auto;max-width:680px;padding:48px 24px}</style>
</head>
<body>
<main>
<h1>Too many requests</h1>
<p>Your network loaded many Quorix pages within a minute. Try again in ${wait}.</p>
<p><a href="">Load this page again</a></p>
</main>
</body>
</html>
`;
  return new Response(html, {
    status: 429,
    headers: { "Content-Type": "text/html; charset=utf-8", "Cache-Control": "no-store", "Retry-After": String(seconds) },
  });
}
