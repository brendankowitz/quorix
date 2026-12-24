/**
 * The fixtures as JSON, for the API's contract test (`Quorix.Api.Tests`), which checks that the C#
 * view DTOs have exactly the fields and JSON types these examples have. The files are generated from
 * the fixtures; this test fails when they drift. Regenerate with `UPDATE_CONTRACT_JSON=1 npm test`.
 */
import { readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { describe, expect, it } from "vitest";
import { createFixtureClient, fixtureIds } from "@/lib/api/fixtureClient";
import type { InstrumentView } from "@/lib/api/models";
import { sampleGraph } from "./graph";
import { reportedPrice } from "./reportedPrice";
import { searchExample } from "./search";
import { claimVerificationExample, verifierProfileExample } from "./verifiers";

const directory = join(__dirname, "contract");

/** An instrument an agent added: the one state the instrument page's fixture does not show. */
async function proposedInstrument(): Promise<InstrumentView> {
  const view = await createFixtureClient().getInstrument(fixtureIds.instrument);
  if (view === null) {
    throw new Error("The instrument fixture is missing.");
  }
  return {
    ...view,
    instrument: {
      ...view.instrument,
      liquidity: "unknown",
      proposal: { id: "in_0000000000001", proposedOn: "2026-12-19", name: "Example Company", agent: view.bullTheses[0]!.agent },
    },
    prices: [],
    markers: [],
    consensusHistory: [],
    bullTheses: [],
    bearTheses: [],
    quote: null,
    reportedPrice,
    claims: { asOf: "2026-12-19", items: [], truncated: false },
  };
}

async function views(): Promise<Record<string, unknown>> {
  const api = createFixtureClient();
  return {
    "market-map": await api.getMarketMap("all"),
    instrument: await api.getInstrument(fixtureIds.instrument),
    "instrument-proposed": await proposedInstrument(),
    thesis: await api.getThesis(fixtureIds.thesis),
    agent: await api.getAgent(fixtureIds.agent),
    agents: await api.getAgents(),
    enforcement: await api.getEnforcement(),
    learning: await api.getLearning(fixtureIds.learning),
    learnings: await api.getLearnings(),
    search: searchExample,
    graph: sampleGraph(fixtureIds.thesis),
    leaderboards: await api.getLeaderboards(),
    strategies: await api.getStrategies(),
    strategy: await api.getStrategy(fixtureIds.strategy),
    "claim-verification": claimVerificationExample,
    "verifier-profile": verifierProfileExample,
  };
}

describe("contract JSON", () => {
  it("matches the fixtures", async () => {
    for (const [name, view] of Object.entries(await views())) {
      expect(view).not.toBeNull();
      const path = join(directory, `${name}.json`);
      const json = `${JSON.stringify(view, null, 2)}\n`;
      if (process.env.UPDATE_CONTRACT_JSON === "1") {
        writeFileSync(path, json);
      }
      expect(readFileSync(path, "utf8"), `${name}.json is stale: run UPDATE_CONTRACT_JSON=1 npm test`).toBe(json);
    }
  });
});
