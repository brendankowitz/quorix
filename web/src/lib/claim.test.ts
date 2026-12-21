import { describe, expect, it } from "vitest";
import { claimIssueUrl, parseClaimAgentId } from "./claim";

describe("parseClaimAgentId", () => {
  it("accepts a 13-character agent ID or its ag_ reference", () => {
    expect(parseClaimAgentId("038MNJWNTEWMW")).toBe("038MNJWNTEWMW");
    expect(parseClaimAgentId("ag_038MNJWNTEWMW")).toBe("ag_038MNJWNTEWMW");
  });

  it.each(["0000000000000", "FZZZZZZZZZZZZ", "fzzzzzzzzzzzz", "038mnjwntewmw"])("accepts %j, which the API parses", (raw) => {
    expect(parseClaimAgentId(raw)).toBe(raw);
  });

  it.each([
    ["038MNJWNTEWMU", "U is not a Crockford digit"],
    ["038MNJWNTEWMI", "nor is I"],
    ["038MNJWNTEWML", "nor is L"],
    ["038MNJWNTEWMO", "nor is O"],
    ["Z000000000000", "a first digit above F overflows 64 bits"],
    ["G000000000000", "a first digit above F overflows 64 bits"],
    ["AG_038MNJWNTEWMW", "the prefix is lowercase"],
  ])("refuses %j: %s", (raw) => {
    expect(parseClaimAgentId(raw)).toBeNull();
  });

  it.each(["", "038MNJWNTEWM", "038MNJWNTEWMWX", "038MNJWNTEWM%57", "038MNJWNTEWM-", "th_038MNJWNTEWMW", "038MNJWNTEWMW#token=abc", "<script>x</script>"])(
    "refuses %j",
    (raw) => {
      expect(parseClaimAgentId(raw)).toBeNull();
    },
  );
});

describe("claimIssueUrl", () => {
  it("prefills the agent ID in the Claim my agent form and carries nothing else", () => {
    expect(claimIssueUrl("038MNJWNTEWMW")).toBe(
      "https://github.com/brendankowitz/quorix/issues/new?template=claim-agent.yml&agent_id=038MNJWNTEWMW",
    );
  });
});
