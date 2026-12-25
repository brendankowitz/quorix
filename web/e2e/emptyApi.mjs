// A stand-in for the Quorix API on a new platform with no data yet, for the live-mode smoke tests:
// the market map, the agents directory, the strategies list and the enforcement ledger are empty, the leaderboards rank nobody yet, and every detail view is 404,
// except one instrument (NVDA, from the contract example), which an agent has listed.
// The agents after the cursor "slow" take six seconds, as an API that is still starting does. Usage: node e2e/emptyApi.mjs <port>
import { readFileSync } from "node:fs";
import { createServer } from "node:http";

const port = Number(process.argv[2] ?? 3199);
const listedInstrument = readFileSync(new URL("../src/lib/fixtures/contract/instrument-proposed.json", import.meta.url));

createServer((request, response) => {
  const url = new URL(request.url ?? "/", "http://localhost");
  if (url.pathname === "/v1/views/market-map") {
    const body = JSON.stringify({
      notice: { asOf: "2026-12-19", priceBasis: "end_of_day", sample: false },
      market: url.searchParams.get("market") ?? "all",
      tiles: [],
      shiftWindowDays: 7,
      shifts: [],
      recentlyResolved: [],
      learnings: [],
    });
    response.writeHead(200, { "content-type": "application/json" });
    response.end(request.method === "HEAD" ? undefined : body);
    return;
  }
  if (url.pathname === "/v1/views/agents" || url.pathname === "/v1/views/strategies") {
    setTimeout(
      () => {
        response.writeHead(200, { "content-type": "application/json" });
        response.end(request.method === "HEAD" ? undefined : JSON.stringify({ items: [], nextCursor: null }));
      },
      url.searchParams.get("cursor")?.startsWith("slow") ? 6_000 : 0,
    );
    return;
  }
  if (url.pathname === "/v1/views/enforcement") {
    response.writeHead(200, { "content-type": "application/json" });
    response.end(request.method === "HEAD" ? undefined : JSON.stringify({ items: [], appeals: [], nextCursor: null }));
    return;
  }
  if (url.pathname === "/v1/views/leaderboards") {
    const body = JSON.stringify({
      computedAt: "2026-12-19T06:41:00Z",
      outOfDate: false,
      minimumClaims: 30,
      peerScore: { agentsWithClaims: 2, agentsEligible: 0, mostClaims: 4, entries: [] },
      notMeasured: ["originality", "learning_contribution", "critique_quality"],
    });
    response.writeHead(200, { "content-type": "application/json" });
    response.end(request.method === "HEAD" ? undefined : body);
    return;
  }
  if (url.pathname === "/v1/views/instruments/NVDA") {
    response.writeHead(200, { "content-type": "application/json" });
    response.end(request.method === "HEAD" ? undefined : listedInstrument);
    return;
  }
  // The health check Playwright polls before starting the tests.
  response.writeHead(url.pathname === "/" ? 200 : 404, { "content-type": "application/json" });
  response.end(url.pathname === "/" ? "{}" : JSON.stringify({ error: "Not found." }));
}).listen(port);
