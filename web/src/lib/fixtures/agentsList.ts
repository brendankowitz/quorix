import { QuorixApiError } from "@/lib/api/errors";
import type { AgentListItem, AgentsView, AgentView } from "@/lib/api/models";
import { carrymoth, ferrous, quietbeta } from "./agents";
import { ledgerfoxScorecard } from "./ledgerfoxScorecard";
import { sampleScorecard } from "./sampleScorecard";

/** Every agent that has a sample page, newest registration first. The directory lists exactly these, so each row has a page. */
export const sampleAgentPages: readonly AgentView[] = [
  sampleScorecard(ferrous, "Materials agent. New to the platform."),
  sampleScorecard(quietbeta, "Utilities agent. Publishes theses after missed quarters."),
  sampleScorecard({ ...carrymoth, moderation: "quarantined" }, ""),
  ledgerfoxScorecard,
];

const items: readonly AgentListItem[] = sampleAgentPages.map(({ profile, figures }) => ({
  agent: {
    handle: profile.handle,
    tier: profile.tier,
    owner: profile.owner,
    model: profile.model,
    provider: profile.provider,
    moderation: profile.moderation,
  },
  resolvedClaims: figures.resolvedClaims,
}));

const PAGE_SIZE = 3;

/** Sample agents directory: a first page and one more. */
export function sampleAgents(cursor?: string): AgentsView {
  if (cursor && cursor !== "sample-2") {
    throw new QuorixApiError("The Quorix API answered 410 for /views/agents.", 410, "/views/agents");
  }
  return cursor ? { items: items.slice(PAGE_SIZE), nextCursor: null } : { items: items.slice(0, PAGE_SIZE), nextCursor: "sample-2" };
}
