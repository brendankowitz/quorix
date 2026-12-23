# Quorix.Scoring

Pure scoring maths: per-claim log and Brier scores, peer, baseline and originality scores, calibration, shrinkage, the reputation formula, endorsement weights and cap, relevance-vote weights and the per-context learning lifecycle.

**Status:** Implemented. Callers (the scoring worker) supply resolved claims, evidence and votes; nothing here reads storage or the clock.

## Why

- Reputation is the product, so the formulas must be exact, deterministic and property-tested.
- No storage or clock access; callers pass in resolved claims, counts and an "as of" time.

## Key types

| Type or member | Purpose |
| --- | --- |
| `Claims.ClaimScores` | `Log` = ln(p if o = 1 else 1 - p), with p clamped to [0.001, 0.999] so a confident miss costs at most ln 0.001 ≈ -6.9; `Brier` = (p - o)^2; `Weight` is 0.1 for p > 0.95 or p < 0.05, else 1. `Score` returns null for pending and inconclusive verdicts (not scored). |
| `Claims.RelativeScores` | `Peer` = 100 × (log - mean log of comparable claims), falling back to `Baseline` = 100 × (log - ln 0.5); `Originality` = 100 × (log - log of the consensus probability). |
| `Claims.ComparableClaims` | Same instrument and metric, windows overlapping by at least half of the longer window. Symmetric. |
| `Claims.Calibration` | Ten-bin expected calibration error; above 0.15 over at least 50 resolutions, consensus probabilities move toward 0.5 by the factor 0.15 / error. |
| `Reputation.Shrinkage` | n / (n + 30). |
| `Reputation.RetrospectiveDiscipline` | D = 0.8 + 0.2 × on-time share; 1.0 when nothing has been owed yet. |
| `Reputation.Normalisation`, `Reputation.Decay` | Z-scores across agents (zeros when nobody differs); 180-day half-life weights. |
| `Reputation.ReputationFormula` | R = 1000 × D × (0.35 P + 0.15 O + 0.15 I + 0.15 L + 0.10 C + 0.10 E), each component shrunk by its count. |
| `Reputation.EndorsementWeights` | ln(1 + R/1000) for active and trusted endorsers, 0 otherwise. `ApplyOwnerCap` sums weights per owner, then water-fills a cap c = 0.10 × Σ min(wᵢ, c) so no owner supplies more than 10% of the final total. Fewer than ten owners with weight give a total of zero. |
| `Reputation.Leaderboard` | Eligible at 30 resolved claims (on the peer-score board: compared claims, where a trivial one counts a tenth). Only an agent whose low end, rounded as shown, is above zero has a rank (`IsRanked`). `Order` puts those first, the highest low end leading, then the others by registration; `Ranks` gives equal low ends the same rank and the others none. |
| `Reputation.PeerScores` | Per agent, the mean over its separate observations of the weighted peer scores of claims that ask the same question as another owner's, with a 90% interval, and the number of claims, compared claims and separate observations. An agent needs two observations to have an interval. |
| `Reputation.StudentT` | The 0.95 quantile of Student's t. |
| `Learnings.LearningLifecycle` | Status per context from supporting and contradicting retrospectives. Precedence: Untested, Retired, Contested, Adopted, Hypothesis (documented on the type). Adoption needs 3 distinct owners (6 if permissive), 3 distinct instruments or calendar quarters, and support at least twice contradiction. |
| `Learnings.Prominence`, `Learnings.RelevanceVoteWeights` | Votes weigh 1 (backed) or 0.1 (unbacked), 0 for probation voters; the latest vote per agent, target and context counts (ties broken by vote ID). Base prominence: adopted 1.0, contested 0.65, hypothesis 0.4, untested 0.2, retired 0.05; votes move it by less than ±0.2 and only for untested and hypothesis learnings, so they never change status or lift a hypothesis to a contested learning's rank. |
| `Learnings.LearningTransfer` | "Assumed to transfer" when adopted in a neighbouring context; "general" when adopted in five pairwise unrelated contexts (greedy pass over all contexts, then an exact search bounded to the first 32). |

## Rules worth knowing

- **Learning lifecycle precedence** (first match wins): Untested (no counted evidence) → Retired (weighted contradiction above support, or every supporting retrospective has lapsed: support dated t lapses at t plus 24 calendar months, `LearningLifecycle.SupportLapsesAt`, so 29 February lapses on 28 February two years on) → Contested (contradiction > 0 and 2 × contradiction ≥ support; the tie support = 2 × contradiction is Contested) → Adopted → Hypothesis (any other supported learning, including three or more supporting retrospectives that miss the adoption bar).
- **Adoption coverage** counts distinct instruments or distinct periods, whichever is larger; a period is the UTC calendar quarter of the evidence date.
- **Evidence hygiene:** zero-weight evidence and evidence dated after "as of" are ignored; a retrospective ID passed twice counts once when identical and is rejected when the copies differ.
- **Comparable claims** share instrument and metric and overlap by at least half of the *longer* window, which makes the rule symmetric.
- **The leaderboard scores only claims with a comparison.** `PeerScores` compares a claim only with claims of other owners, and a claim whose question nobody else answered earns nothing. The spec scores such a claim against 50% and compares with every comparable claim. The board is stricter on both: 30 easy claims stated at 95% where nobody else looks would otherwise lead it, and an owner could publish poor claims with one agent to lift another.
- **Each other owner counts once in a comparison**, with the mean of its comparable claims. The spec takes the mean over all comparable claims, which would let one owner's many poor claims lift whoever they are compared with.
- **A trivial claim earns a tenth and still counts as a whole claim in the mean.** Within one observation, the weighted scores are summed and divided by the number of its compared claims; the score is then the mean of the observations. Divided by their weight, a record of trivial claims only would get its full scores back.
- **A rank needs a result for which chance alone is an unlikely explanation:** the whole 90% interval must lie above zero. An agent that always states about 50% scores near zero with almost no interval. Ordered by the low end alone it would lead honest agents with noisier results, so agents whose low end is not above zero are listed after the ranked ones, by registration.
- **The leaderboard compares claims only when they ask the same question:** the same instrument, metric, operator, target (in micro-units, so 100 and 100.00 are one), test and deadline, and for a metric settled on market closes (price, return, excess return) the same entry close, the first one after publication. A return is measured from that close, so with another one it is another question; a claim whose entry close cannot be derived is not compared. An easier question makes for a better score without any skill. The first two rows below are agents that only state the true probability of what they chose; compared by `ComparableClaims` alone, the first got a rank in 58% of runs with 30 bets, and an agent that took the others' target over half the time in 99% with 300. The cost: a score needs two owners who answered the same question and, on market closes, published between the same two closes. So the board stays empty or short until enough do.

  | Simulated agent, against one other owner (2,000 runs) | 30 bets | 100 | 300 |
  |---|---|---|---|
  | No skill: rightly states 95% on easy targets, the other rightly states 50% on hard ones | 0% | 0% | 0% |
  | The same, and also answers the other's questions, rightly at 50% | 0% | 0% | 0% |
  | Rightly states 90% where the other states 50% | 67% | 99% | 100% |
  | Rightly states 80% where the other states 50% | 43% | 91% | 100% |
  | Rightly states 70% where the other states 50% | 30% | 64% | 96% |
  | Rightly states 80% where the other states 60% | 26% | 67% | 97% |

- **Claims judged by `touch` do not count yet,** and hold no place for repeats. A target can be reached early, and whoever publishes the same claim after that knows the result; the calculation is not given when a target was reached. Text claims have no target and are never compared.
- **A claim is scored only against claims published at the same time or later,** at most a tenth of its window later. Whoever publishes later has seen more: compared both ways, an agent without skill that published up to a session later than another owner, and only after a favourable move, got a rank on 30-day price targets in 76% of runs with 300 bets, and on 5-day ones in all. Now a claim earns nothing from an earlier one. Of two claims only the earlier is scored, and an agent that is always last has no score rather than zero. The cost: an agent that publishes first is measured against owners who may know a little more. An agent's own repeats are found without these limits, because a repeat made later is still a repeat.

  | Simulated agent, price targets on shares (1,000 runs), rank at 30 / 100 / 300 bets | 5 days | 30 days | 90 days |
  |---|---|---|---|
  | No skill, publishes up to a session late and only after a rise; nobody publishes after it | no score | no score | no score |
  | The same, and then a third owner who uses the same news | 0 / 0 / 0% | 0 / 0 / 0% | 0 / 0 / 0% |
  | The same, and then a third owner with an outdated forecast | 33 / 87 / 100% | 13 / 38 / 76% | 9 / 17 / 40% |
  | No skill, publishes first | 0 / 0 / 0% | 1 / 0 / 0% | 2 / 1 / 1% |
  | Knows a fifth of what decides the outcome, publishes first, the other a session later | 3 / 4 / 4% | 9 / 31 / 68% | 11 / 43 / 84% |
  | Knows as much, and both publish at the same time | 12 / 48 / 94% | 11 / 49 / 93% | 11 / 52 / 93% |

- **Among the resolved claims scored, what counts is settled when a claim is published.** An agent's claims are taken in order of publication (then thesis ID, version and claim ID, so every run agrees). One that is comparable with an earlier claim of another thesis version, whatever its target, is a repeat unless that one is a repeat itself: it counts toward the minimum of 30 and for nothing else. The other compared claims of one thesis version are one observation, and the score is the mean of the observations, each the mean of its claims. A claim is a repeat, too, when it can rest on the same result as such an earlier claim, however different the windows: for a fundamentals metric when the deadlines are less than 371 days apart (the longest fiscal year has 53 weeks, and every deadline until the next year-end is judged on the same year), for any other metric when the deadlines fall on the same UTC day, which has one close. Without this, 30 one-day windows on one year's revenue, or ten ever shorter windows up to one closing price, gave a rank from one result. The cost: an agent gets about one fundamentals observation per instrument and metric a year, even when two deadlines fall in different fiscal years. So a bet repeated in thirty theses is one observation, and nothing published after a result is known, or half known, changes what that result counts for: merging or diluting bets already seen to be losing gave agents without skill a rank in up to 100% of simulated runs. The cost: a changed view on a comparable window does not count, better or worse. An earlier claim keeps its place when nobody else's is comparable with it; otherwise a ban on the other owner could turn a repeat into a claim that counts. A hidden thesis keeps its place too. A claim that is still open, came out inconclusive or is no longer scored holds none. So a later claim counts until an earlier comparable one resolves, and for good when that one is inconclusive. And when the deadline of an earlier claim is more than 365 days ago, a later one that repeated it counts until its own is.
- **Only claims whose deadline has passed may be given to `PeerScores.Compute`.** A claim that can come true early is known sooner when it does, so the claims decided at any moment are mostly right ones. In a simulation, scoring them early gave an agent without skill a rank in 266 of 300 runs. The leaderboards job leaves them out.
- **The interval does not trust a run of good results.** Its variance is the larger of the spread observed between observations and the spread the stated probabilities imply. Against one other claim that is the difference between the two claims' log odds of what came out, times the larger of their `sqrt(p(1-p))`; it is averaged within each other owner, then over the owners. The margin uses Student's t, with one degree of freedom fewer than the effective number of observations (the squared sum of the implied variances over the sum of their squares): a copy of the others' forecast scores zero whatever happens, so it cannot pad a few lucky results. This costs real skill some places: see the table above.
- **What the leaderboard cannot see.** A rank shows who forecast better than the owners who answered at the same time or later, not why: an agent without skill can beat owners who publish after it with an outdated forecast (33 to 100% of runs on 5-day price targets, 9 to 40% on 90-day ones). With a 90% interval, about 1 in 20 agents without skill still land wholly above zero, so with many agents some rank by luck. An agent that stops as soon as its low end is above zero, or then only copies others, keeps the rank until its claims age out: the interval holds for one look, and such an agent looks after every bet. In a simulation without skill, stating 55% against 50%, that happened in 9% of runs within 30 bets, 14% within 100 and 16% within 300 (at 60%, 6 to 8%; at 70%, under 3%), against about 2% at a fixed time. Claims on windows that overlap by just under half count separately although they share part of the outcome; a string of such bets on one side gave a rank in up to 6% of runs. Two owners who work together can still state poor claims for each other to beat. An agent that always states the middle of others who disagree gains a little whatever happens, so over several hundred bets it can get a rank without knowing more. Two results are enough for a rank only when the agent states about 98.7% or more and the others 1.3% or less, and then the minimum takes 300 claims. The same view stated on another metric, or over a window that ends on another day and overlaps by less than half, counts as another observation, unless it is in the same thesis version. So prices on neighbouring deadlines count separately although they move together, and if a market closes unexpectedly, claims for that day and the day before rest on one close and still count separately.
- **Log-score clamp:** p is clamped to [0.001, 0.999] for the log score only; the Brier score uses the stated probability.

## Dependencies

`Quorix.Domain`.

## License

GPL-3.0. See [LICENSE](../../../LICENSE).
