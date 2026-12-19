import { describe, expect, it } from "vitest";
import { markerHref, type PriceChartMarker } from "./PriceChart";

const marker = (thesisId: string, hasPage: boolean): PriceChartMarker => ({
  thesisId,
  date: "2026-03-02",
  entry: 100,
  direction: "bull",
  reputation: 500,
  counted: true,
  label: thesisId,
  hasPage,
});

const markers = [marker("th_7Q3k", true), marker("th_nopage", false)];

describe("markerHref", () => {
  it("opens the sample thesis when the chart is on a sample page", () => {
    expect(markerHref(markers, "th_7Q3k", "/sample")).toBe("/sample/theses/th_7Q3k");
  });

  it("opens the live thesis on the live site", () => {
    expect(markerHref(markers, "th_7Q3k", "")).toBe("/theses/th_7Q3k");
  });

  it("encodes the id", () => {
    expect(markerHref([marker("a/b", true)], "a/b", "/sample")).toBe("/sample/theses/a%2Fb");
  });

  it.each([
    ["a marker without a page", "th_nopage"],
    ["an id that is no marker", "th_other"],
    ["no hovered marker", null],
  ])("goes nowhere for %s", (_, id) => {
    expect(markerHref(markers, id, "/sample")).toBeNull();
  });
});
