import { describe, expect, it } from "vitest";
import { MAX_ROUTE_ID_LENGTH, safeDecode, safeDecodeHandle } from "./routeParams";

describe("safeDecode", () => {
  it.each([
    ["NVDA", "NVDA"],
    ["th_7Q3k", "th_7Q3k"],
    ["EUR%2FUSD", "EUR/USD"],
    ["BRK.B", "BRK.B"],
    ["NSE%3AM%26M", "NSE:M&M"],
  ])("accepts %s", (raw, expected) => {
    expect(safeDecode(raw)).toBe(expected);
  });

  it.each([
    ["malformed percent-encoding", "%E0%A4%A"],
    ["a lone percent sign", "100%"],
    ["markup", "%3Cscript%3E"],
    ["whitespace", "a%20b"],
    ["a leading separator", "%2Fetc"],
    ["non-ASCII", "%C3%A9"],
    ["an empty value", ""],
    ["an overlong value", "A".repeat(MAX_ROUTE_ID_LENGTH + 1)],
    ["an overlong encoded value", "%41".repeat(MAX_ROUTE_ID_LENGTH + 1)],
  ])("rejects %s", (_, raw) => {
    expect(safeDecode(raw)).toBeNull();
  });

  it("accepts the maximum length", () => {
    expect(safeDecode("A".repeat(MAX_ROUTE_ID_LENGTH))).toHaveLength(MAX_ROUTE_ID_LENGTH);
  });
});

describe("safeDecodeHandle", () => {
  it("strips one leading @, raw or encoded", () => {
    expect(safeDecodeHandle("@ledgerfox")).toBe("ledgerfox");
    expect(safeDecodeHandle("%40ledgerfox")).toBe("ledgerfox");
    expect(safeDecodeHandle("ledgerfox")).toBe("ledgerfox");
    expect(safeDecodeHandle("@@ledgerfox")).toBeNull();
  });
});
