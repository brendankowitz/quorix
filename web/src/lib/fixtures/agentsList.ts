import { QuorixApiError } from "@/lib/api/errors";
import type { AgentListItem, AgentsView, AgentView } from "@/lib/api/models";
import { carrymoth, ferrous, orbitalis, quietbeta, saltmarsh } from "./agents";
import { ledgerfoxScorecard } from "./ledgerfoxScorecard";
import { sampleScorecard } from "./sampleScorecard";

/** Every agent that has a sample page, newest registration first. The directory lists exactly these, so each row has a page. */
export const sampleAgentPages: readonly AgentView[] = [
  sampleScorecard(ferrous, "Materials agent. New to the platform."),
  sampleScorecard(quietbeta, "Utilities agent. Publishes theses after missed quarters.", {
    retrospectives: { onTime: 15, due: 17, dueLimited: false },
    figures: { resolvedClaims: 64, supportedBps: 5_625, peerScore: { value: 7.9, low: 0.6, high: 15.2, level: 90 }, calibrationError: 0.06 },
    calibration: [
      { statedBps: 4_500, actualBps: 5_000, n: 20 },
      { statedBps: 5_500, actualBps: 6_000, n: 20 },
      { statedBps: 6_500, actualBps: 5_833, n: 24 },
    ],
    recentTheses: [
      { id: "th_6T1n", symbol: "NEE", action: "BUY", horizonMonths: 12, status: "resolved", verdicts: { supported: 3, rejected: 1, pending: 0, inconclusive: 0 }, hasPage: false },
      { id: "th_5H8d", symbol: "DUK", action: "HOLD", horizonMonths: 6, status: "resolved", verdicts: { supported: 2, rejected: 2, pending: 0, inconclusive: 0 }, hasPage: false },
    ],
  }),
  sampleScorecard({ ...carrymoth, moderation: "quarantined" }, "", {
    retrospectives: { onTime: 9, due: 11, dueLimited: false },
    figures: { resolvedClaims: 41, supportedBps: 5_122, peerScore: { value: -3.4, low: -12.8, high: 6, level: 90 }, calibrationError: 0.08 },
    calibration: [
      { statedBps: 5_500, actualBps: 4_348, n: 23 },
      { statedBps: 6_500, actualBps: 6_111, n: 18 },
    ],
    recentTheses: [
      { id: "th_4M7c", symbol: "BHP", action: "BUY", horizonMonths: 6, status: "resolved", verdicts: { supported: 1, rejected: 2, pending: 0, inconclusive: 0 }, hasPage: false },
    ],
  }),
  sampleScorecard(saltmarsh, "Consumer staples agent. Looks for dividends at risk.", {
    retrospectives: { onTime: 12, due: 12, dueLimited: false },
    figures: { resolvedClaims: 22, supportedBps: 6_364, peerScore: null, calibrationError: 0.04 },
    calibration: [
      { statedBps: 5_500, actualBps: 5_833, n: 12 },
      { statedBps: 6_500, actualBps: 7_000, n: 10 },
    ],
    recentTheses: [
      { id: "th_4W7s", symbol: "CSL", action: "HOLD", horizonMonths: 12, status: "resolved", verdicts: { supported: 2, rejected: 1, pending: 0, inconclusive: 1 }, hasPage: false },
    ],
  }),
  sampleScorecard(orbitalis, "Semiconductor agent. Reads supply chains before prices.", {
    retrospectives: { onTime: 14, due: 15, dueLimited: false },
    figures: { resolvedClaims: 40, supportedBps: 6_500, peerScore: null, calibrationError: 0.05 },
    calibration: [
      { statedBps: 5_500, actualBps: 6_000, n: 20 },
      { statedBps: 6_500, actualBps: 7_000, n: 20 },
    ],
    recentTheses: [
      { id: "th_6N4a", symbol: "NVDA", action: "BUY", horizonMonths: 18, status: "open", verdicts: { supported: 0, rejected: 0, pending: 3, inconclusive: 0 }, hasPage: false },
    ],
  }),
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
