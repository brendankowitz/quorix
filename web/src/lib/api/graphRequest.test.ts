import { describe, expect, it } from "vitest";
import { parseGraph } from "./graphRequest";

describe("parseGraph", () => {
  it("treats a missing or blank node as none", () => {
    expect(parseGraph({})).toEqual({ kind: "empty" });
    expect(parseGraph({ node: "  " })).toEqual({ kind: "empty" });
  });

  it("reads the ID of each type the graph starts from", () => {
    for (const node of ["th_1", "st_1", "ln_1", "cr_1", "rt_1"]) {
      expect(parseGraph({ node: ` ${node} ` })).toEqual({ kind: "node", node });
    }
  });

  it("refuses anything else without a request, and repeats at most 64 characters of it", () => {
    for (const node of ["ag_1", "ow_1", "th_", "th_a/b", "TH_1", "th_1&x=1", `th_${"a".repeat(41)}`]) {
      expect(parseGraph({ node }).kind).toBe("problem");
    }
    expect(parseGraph({ node: "x".repeat(200) })).toEqual({ kind: "problem", node: "x".repeat(64) });
  });
});
