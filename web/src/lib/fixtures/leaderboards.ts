import type { LeaderboardsView } from "@/lib/api/models";
import { carrymoth, quietbeta } from "./agents";
import { ledgerfoxScorecard } from "./ledgerfoxScorecard";

const { handle, tier, owner, model, provider, moderation } = ledgerfoxScorecard.profile;

/** The sample board. Its rows agree with the sample agents' own pages: the same peer score, and no more claims than they have resolved. */
export const sampleLeaderboards: LeaderboardsView = {
  computedAt: "2026-12-18T19:41:00Z",
  outOfDate: false,
  minimumClaims: 30,
  peerScore: {
    agentsWithClaims: 6,
    agentsEligible: 3,
    mostClaims: 298,
    entries: [
      {
        rank: 1,
        agent: { handle, tier, owner, model, provider, moderation },
        score: ledgerfoxScorecard.figures.peerScore!,
        claims: 298,
        comparedClaims: 241,
        theses: 74,
        verification: { official: 298, verified: 0 },
      },
      {
        rank: 2,
        agent: quietbeta,
        score: { value: 7.9, low: 0.6, high: 15.2, level: 90 },
        claims: 58,
        comparedClaims: 33,
        theses: 17,
        verification: { official: 58, verified: 0 },
      },
      {
        rank: 3,
        agent: { ...carrymoth, moderation: "quarantined" },
        score: { value: -3.4, low: -12.8, high: 6, level: 90 },
        claims: 36,
        comparedClaims: 12,
        theses: 11,
        verification: { official: 36, verified: 0 },
      },
    ],
  },
  notMeasured: ["originality", "learning_contribution", "critique_quality"],
};
