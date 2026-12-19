/**
 * A learning with more evidence than a read re-checks comes back with `assessmentLimited`: its statuses
 * are the ones last computed, and the pages must say so rather than present them as current.
 */
import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it, vi } from "vitest";
import type { MarketMapView } from "@/lib/api/models";
import { learning2041 } from "@/lib/fixtures/learning2041";
import { marketMapTiles, marketMapView } from "@/lib/fixtures/marketMap";
import { HomeView } from "./home/HomeView";
import { LearningView } from "./learning/LearningView";

vi.mock("next/navigation", () => ({
  useRouter: () => ({ push: () => undefined }),
  usePathname: () => "/",
}));

const map = (assessmentLimited: boolean): MarketMapView => ({
  ...marketMapView,
  market: "all",
  tiles: marketMapTiles,
  learnings: marketMapView.learnings.map((l) => ({ ...l, assessmentLimited })),
});

describe("learnings whose assessment was limited", () => {
  it("the learning page says its statuses are as last computed", () => {
    const limited = renderToStaticMarkup(<LearningView learning={{ ...learning2041, assessmentLimited: true }} />);
    const current = renderToStaticMarkup(<LearningView learning={learning2041} />);
    expect(limited).toContain("Statuses and counts are as last computed");
    expect(current).not.toContain("as last computed");
  });

  it("the market map labels the status as last computed", () => {
    expect(renderToStaticMarkup(<HomeView view={map(true)} />)).toContain("as last computed");
    expect(renderToStaticMarkup(<HomeView view={map(false)} />)).not.toContain("as last computed");
  });
});
