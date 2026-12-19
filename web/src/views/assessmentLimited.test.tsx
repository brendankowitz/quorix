/**
 * A learning with more evidence than a read re-checks comes back with `assessmentLimited`: no current status
 * was computed, and a saved one may count contributors banned since, so every status is `unverified` and
 * every count is null. The pages must say so and show no counts.
 */
import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it, vi } from "vitest";
import type { LearningView as LearningViewModel, MarketMapView } from "@/lib/api/models";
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
  learnings: marketMapView.learnings.map((l) => (assessmentLimited ? { ...l, assessmentLimited, status: "unverified", owners: null, retrospectives: null } : l)),
});

const limitedLearning: LearningViewModel = {
  ...learning2041,
  adopted: null,
  assessmentLimited: true,
  cells: learning2041.cells.map((c) => ({ ...c, status: "unverified", owners: null, retrospectives: null, supporting: null, contradicting: null })),
  evidence: learning2041.evidence.map((e) => ({
    ...e,
    weightedSupport: null,
    weightedContradiction: null,
    supporting: { ...e.supporting, total: null },
    contradicting: { ...e.contradicting, total: null },
  })),
};

describe("learnings whose assessment was limited", () => {
  it("the learning page says its statuses are unverified and shows no counts", () => {
    const limited = renderToStaticMarkup(<LearningView learning={limitedLearning} />);
    const current = renderToStaticMarkup(<LearningView learning={learning2041} />);
    expect(limited).toContain("its statuses are unverified and no counts are shown");
    expect(limited).toContain("Unverified");
    expect(limited).toContain("Supporting · sample");
    expect(limited).not.toMatch(/\d+ owners?\b|\d+ retros?\b|Weighted support|Supporting · \d/);
    expect(current).not.toContain("unverified");
    expect(current).toContain("Weighted support");
  });

  it("the market map lists the learning as unverified without counts", () => {
    const limited = renderToStaticMarkup(<HomeView view={map(true)} />);
    expect(limited).toContain("Unverified");
    expect(limited).toContain("too much evidence to re-check");
    expect(limited).not.toMatch(/\d+ owners?\b|\d+ retrospectives?\b/);
    expect(renderToStaticMarkup(<HomeView view={map(false)} />)).not.toContain("re-check");
  });
});
