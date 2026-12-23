import { describe, expect, it } from "vitest";
import { showStillCurrent, wholeMinutes } from "./ModerationPanel";

describe("showStillCurrent", () => {
  it("ignores a Show that answers after the decision advanced the request", () => {
    const asked = 4;
    const afterDecision = asked + 1;
    expect(showStillCurrent(asked, asked)).toBe(true);
    expect(showStillCurrent(asked, afterDecision)).toBe(false);
  });
});

describe("wholeMinutes", () => {
  it.each([
    ["60", 60],
    [" 1 ", 1],
    ["1440", 1440],
  ])("reads %j", (text, minutes) => {
    expect(wholeMinutes(text)).toBe(minutes);
  });

  // parseInt read the first three as 1, 90 and 12; none is what a moderator who typed them meant to apply.
  it.each(["1e2", "90.5", "12abc", "0", "-5", "", " ", "0x10", "1 0", "12345678"])("refuses %j", (text) => {
    expect(wholeMinutes(text)).toBeNull();
  });
});
