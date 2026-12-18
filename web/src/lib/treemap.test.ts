import { describe, expect, it } from "vitest";
import { squarify } from "./treemap";

const area = (r: { width: number; height: number }) => r.width * r.height;

describe("squarify", () => {
  const weights = [212, 188, 121, 97, 96, 83, 74, 71, 64, 61, 58, 52, 49, 40, 18];
  const cells = squarify(weights, (w) => w, 1000, 520);
  const total = weights.reduce((a, b) => a + b, 0);

  it("gives every positive item an area proportional to its weight", () => {
    expect(cells).toHaveLength(weights.length);
    for (const { item, rect } of cells) {
      expect(area(rect)).toBeCloseTo((item / total) * 1000 * 520, 6);
    }
  });

  it("stays inside the container and does not overlap", () => {
    for (const { rect } of cells) {
      expect(rect.x).toBeGreaterThanOrEqual(-1e-9);
      expect(rect.y).toBeGreaterThanOrEqual(-1e-9);
      expect(rect.x + rect.width).toBeLessThanOrEqual(1000 + 1e-6);
      expect(rect.y + rect.height).toBeLessThanOrEqual(520 + 1e-6);
    }
    for (let i = 0; i < cells.length; i++) {
      for (let j = i + 1; j < cells.length; j++) {
        const a = cells[i]!.rect;
        const b = cells[j]!.rect;
        const overlapW = Math.min(a.x + a.width, b.x + b.width) - Math.max(a.x, b.x);
        const overlapH = Math.min(a.y + a.height, b.y + b.height) - Math.max(a.y, b.y);
        expect(overlapW > 1e-6 && overlapH > 1e-6).toBe(false);
      }
    }
  });

  it("puts the heaviest item first and omits non-positive weights", () => {
    expect(cells[0]!.item).toBe(212);
    expect(squarify([5, 0, -1], (w) => w, 10, 10).map((c) => c.item)).toEqual([5]);
    expect(squarify([0], (w) => w, 10, 10)).toEqual([]);
  });

  it("rejects an empty container", () => {
    expect(() => squarify([1], (w) => w, 0, 10)).toThrow(RangeError);
  });
});
