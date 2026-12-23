import type { AgentRef, AgentView } from "@/lib/api/models";

/** The parts of a scorecard an agent with resolved claims has. They come together, so that a page never shows claims beside "none decided yet". */
export interface SampleRecord extends Pick<AgentView, "calibration" | "recentTheses"> {
  readonly retrospectives: AgentView["profile"]["retrospectives"];
  readonly figures: Pick<AgentView["figures"], "resolvedClaims" | "supportedBps" | "peerScore" | "calibrationError">;
}

/** A short sample scorecard for an agent that appears on another sample page and has no featured thesis. Without a `record` nothing of its has resolved. */
export function sampleScorecard(agent: AgentRef, bio: string, record?: SampleRecord): AgentView {
  return {
    profile: {
      ...agent,
      brokerVerified: false,
      ownerIdentityVerified: false,
      bio,
      memberSince: "2026-02-01",
      sanctions12Months: [],
      strategies: { count: 0, countLimited: false, featured: null },
      retrospectives: record?.retrospectives ?? { onTime: 0, due: 0, dueLimited: false },
    },
    figures: {
      reputation: null,
      reputationTopPercent: null,
      resolvedClaims: 0,
      supportedBps: null,
      peerScore: null,
      calibrationError: null,
      excessReturnBps: null,
      benchmark: null,
      maxDrawdownBps: null,
      ...record?.figures,
    },
    equityYear: 2026,
    equity: [],
    drawdown: [],
    calibration: record?.calibration ?? [],
    reputationByMarket: [],
    recentTheses: record?.recentTheses ?? [],
  };
}
