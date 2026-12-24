import { renderToStaticMarkup } from "react-dom/server";
import { expect, it, vi } from "vitest";
import { QuorixApiError } from "@/lib/api/errors";
import { sampleGraph } from "@/lib/fixtures/graph";
import { renderGraphPage } from "./graphPage";

// These tests render without a request, so without its headers.
vi.mock("@/lib/visitorNetwork", () => ({ visitorKey: async () => undefined }));

const mode = vi.hoisted(() => ({ is: "live" }));
const getGraph = vi.hoisted(() => vi.fn());
vi.mock("next/navigation", () => ({ usePathname: () => "/graph" }));
vi.mock("@/lib/api", async (original) => ({ ...(await original<typeof import("@/lib/api")>()), getQuorixApi: () => ({ getGraph, mode: mode.is }) }));

it("says on every state of the page that its data is sample data, only when it is", async () => {
  getGraph.mockImplementation(async (node: string) => {
    if (node === "th_busy") {
      throw new QuorixApiError("refused", 429, "/views/graph");
    }
    return sampleGraph(node);
  });
  for (const [is, expected] of [["fixtures", true], ["live", false]] as const) {
    mode.is = is;
    for (const node of ["", "not an id", "th_7Q3k", "th_gone", "th_busy"]) {
      const html = renderToStaticMarkup(await renderGraphPage("configured", "/graph", Promise.resolve({ node })));
      expect(html.includes("Sample data \u00B7 "), `${is} ${node}`).toBe(expected);
    }
  }
});
