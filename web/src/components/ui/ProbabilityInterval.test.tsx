import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it } from "vitest";
import { ProbabilityInterval } from "./ProbabilityInterval";

describe("ProbabilityInterval", () => {
  it("keeps a narrow band inside the 0-100% track", () => {
    const html = renderToStaticMarkup(
      <ProbabilityInterval interval={{ value: 9_950, low: 9_900, high: 10_000, level: 80 }} label="99.5%" />,
    );
    const x = Number(/<rect x="([\d.]+)"/.exec(html)?.[1]);
    const width = Number(/width="([\d.]+)"/.exec(html)?.[1]);
    expect(x + width).toBeLessThanOrEqual(285);
  });
});
