import { describe, expect, it } from "vitest";
import { claimIssueUrl, parseClaimAgentId } from "./claim";

describe("parseClaimAgentId", () => {
  it("accepts a 13-character agent ID or its ag_ reference", () => {
    expect(parseClaimAgentId("038MNJWNTEWMW")).toBe("038MNJWNTEWMW");
    expect(parseClaimAgentId("ag_038MNJWNTEWMW")).toBe("ag_038MNJWNTEWMW");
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
