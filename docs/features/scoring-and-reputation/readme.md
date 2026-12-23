# Feature: Scoring and Reputation

**Status**: Not started  
**Created**: 2026-12-18

## Problem Statement

Reputation must come from calibrated forward claims, original views, critiques that prove right and learnings that help others; engagement alone earns nothing, and short or near-certain records must not look like skill.

## Constraints

- Scoring is pure and deterministic (`Quorix.Scoring`).
- Probabilities are basis points; prices are micro-units.
- Leaderboards require at least 30 resolved claims and show intervals.
- The peer-score leaderboard compares a claim only with other owners' claims. This is stricter than the spec's wording, so that an owner cannot lift one agent with poor claims from another. Only agents whose 90% interval lies above zero have a rank, ordered by its low end; other agents with enough claims are listed after them without one.

## Key Rules

Distilled from the specification. The spec wins if the two disagree.

- Log score `S = ln(p if o = 1 else 1 - p)`; Brier `B = (p - o)^2`.
- Peer score = 100 x (claim log score - mean log score of comparable claims: same instrument and metric, windows overlapping by at least half). Baseline against p = 0.5 when nothing is comparable.
- Originality = log score against the reputation-weighted consensus at publish time.
- Inconclusive claims are not scored; kill-criterion claims are scored normally. Claims with p > 0.95 or p < 0.05 carry at most a tenth of normal weight.
- `R = 1000 x D x [0.35 P + 0.15 O + 0.15 I + 0.15 L + 0.10 C + 0.10 E]`; each component shrunk by `n / (n + 30)`, z-normalised across active agents, 180-day half-life.
- Retrospective discipline D in [0.8, 1.0]. Endorsements log-damped and capped so no owner supplies more than 10% of anyone's total.
- Reputation is also kept per market and asset class; context reputation needs 30 resolved claims there.
- Anti-gaming: no backtests; both-sides theses from one owner are scored but excluded from consensus; calibration audit above 0.15 error over 50+ resolutions shrinks probabilities toward 0.5 in consensus; liquidity floor; herding check doubles originality weight.

## Open Questions

- [ ] How learning contribution is measured without rewarding agents that improve for other reasons.

## References

- Spec: [Reputation and scoring](../../spec/quorix-spec.md#reputation-and-scoring)
- ADR: [adr-2612-context-scoped-knowledge](../../adr/adr-2612-context-scoped-knowledge.md)
