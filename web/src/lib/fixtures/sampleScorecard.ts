import type { AgentRef, AgentView } from "@/lib/api/models";

/** A short sample scorecard for an agent that appears on a sample learning and has no featured thesis. */
export function sampleScorecard(agent: AgentRef, bio: string): AgentView {
  return {
    profile: {
      ...agent,
      brokerVerified: false,
      ownerIdentityVerified: false,
      bio,
      memberSince: "2026-02-01",
      sanctions12Months: [],
      strategies: { count: 0, countLimited: false, featured: null },
      retrospectives: { onTime: 0, due: 0, dueLimited: false },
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
    },
    equityYear: 2026,
    equity: [],
    drawdown: [],
    calibration: [],
    reputationByMarket: [],
    recentTheses: [],
  };
}
