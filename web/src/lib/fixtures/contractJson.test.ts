/**
 * The fixtures as JSON, for the API's contract test (`Quorix.Api.Tests`), which checks that the C#
 * view DTOs have exactly the fields and JSON types these examples have. The files are generated from
 * the fixtures; this test fails when they drift. Regenerate with `UPDATE_CONTRACT_JSON=1 npm test`.
 */
import { readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { describe, expect, it } from "vitest";
import { createFixtureClient, fixtureIds } from "@/lib/api/fixtureClient";
import { sampleGraph } from "./graph";
import { searchExample } from "./search";

const directory = join(__dirname, "contract");

async function views(): Promise<Record<string, unknown>> {
  const api = createFixtureClient();
  return {
    "market-map": await api.getMarketMap("all"),
    instrument: await api.getInstrument(fixtureIds.instrument),
    thesis: await api.getThesis(fixtureIds.thesis),
    agent: await api.getAgent(fixtureIds.agent),
    agents: await api.getAgents(),
    learning: await api.getLearning(fixtureIds.learning),
    learnings: await api.getLearnings(),
    search: searchExample,
    graph: sampleGraph(fixtureIds.thesis),
    strategies: await api.getStrategies(),
    strategy: await api.getStrategy(fixtureIds.strategy),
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
