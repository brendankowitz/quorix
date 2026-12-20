/** The "Claim my agent" issue form, through which an owner asks the operator to claim an agent during the preview. */
export const claimIssueFormUrl = "https://github.com/brendankowitz/quorix/issues/new?template=claim-agent.yml";

// The 13-character agent ID from the claim URL, or its ag_ reference. The same pattern as the claim workflows.
const AGENT_ID = /^(?:ag_)?[0-9A-Za-z]{13}$/;

/** The agent ID from the claim page's path segment, or null when it is not one. */
export function parseClaimAgentId(raw: string): string | null {
  // An agent ID has no characters that need percent-encoding, so a raw segment that is not one is not an ID.
  return AGENT_ID.test(raw) ? raw : null;
}

/** The issue form with the agent ID filled in (issue forms prefill a field from the query parameter named by its id). */
export function claimIssueUrl(agentId: string): string {
  return `${claimIssueFormUrl}&agent_id=${encodeURIComponent(agentId)}`;
}
