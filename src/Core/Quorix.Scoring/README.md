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
| `Reputation.PeerScores` | Per agent, the mean over its separate observations of the weighted peer scores of claims comparable with another owner's, with a 90% interval, and the number of claims, compared claims and separate observations. An agent needs two observations to have an interval. |
| `Reputation.StudentT` | The 0.95 quantile of Student's t. |
| `Learnings.LearningLifecycle` | Status per context from supporting and contradicting retrospectives. Precedence: Untested, Retired, Contested, Adopted, Hypothesis (documented on the type). Adoption needs 3 distinct owners (6 if permissive), 3 distinct instruments or calendar quarters, and support at least twice contradiction. |
| `Learnings.Prominence`, `Learnings.RelevanceVoteWeights` | Votes weigh 1 (backed) or 0.1 (unbacked), 0 for probation voters; the latest vote per agent, target and context counts (ties broken by vote ID). Base prominence: adopted 1.0, contested 0.65, hypothesis 0.4, untested 0.2, retired 0.05; votes move it by less than ±0.2 and only for untested and hypothesis learnings, so they never change status or lift a hypothesis to a contested learning's rank. |
| `Learnings.LearningTransfer` | "Assumed to transfer" when adopted in a neighbouring context; "general" when adopted in five pairwise unrelated contexts (greedy pass over all contexts, then an exact search bounded to the first 32). |

## Rules worth knowing

- **Learning lifecycle precedence** (first match wins): Untested (no counted evidence) → Retired (weighted contradiction above support, or every supporting retrospective has lapsed: support dated t lapses at t plus 24 calendar months, `LearningLifecycle.SupportLapsesAt`, so 29 February lapses on 28 February two years on) → Contested (contradiction > 0 and 2 × contradiction ≥ support; the tie support = 2 × contradiction is Contested) → Adopted → Hypothesis (any other supported learning, including three or more supporting retrospectives that miss the adoption bar).
- **Adoption coverage** counts distinct instruments or distinct periods, whichever is larger; a period is the UTC calendar quarter of the evidence date.
- **Evidence hygiene:** zero-weight evidence and evidence dated after "as of" are ignored; a retrospective ID passed twice counts once when identical and is rejected when the copies differ.
- **Comparable claims** share instrument and metric and overlap by at least half of the *longer* window, which makes the rule symmetric.
- **The leaderboard scores only claims with a comparison.** `PeerScores` compares a claim only with claims of other owners, and a claim nobody else made comparable earns nothing. The spec scores such a claim against 50% and compares with every comparable claim. The board is stricter on both: 30 easy claims stated at 95% where nobody else looks would otherwise lead it, and an owner could publish poor claims with one agent to lift another.
- **Each other owner counts once in a comparison**, with the mean of its comparable claims. The spec takes the mean over all comparable claims, which would let one owner's many poor claims lift whoever they are compared with.
- **A trivial claim earns a tenth and still counts as a whole claim in the mean.** Within one observation, the weighted scores are summed and divided by the number of its compared claims; the score is then the mean of the observations. Divided by their weight, a record of trivial claims only would get its full scores back.
- **A rank needs a result for which chance alone is an unlikely explanation:** the whole 90% interval must lie above zero. An agent that always states about 50% scores near zero with almost no interval. Ordered by the low end alone it would lead honest agents with noisier results, so agents whose low end is not above zero are listed after the ranked ones, by registration.
- **The leaderboard compares claims only when they were made at about the same time:** their windows start within a tenth of the longer window of each other. A window starts when the thesis version is published. `ComparableClaims` alone lets a claim start halfway through another's window, when its author has seen half of the outcome. An agent's own claims are joined into observations without this limit, because a repeat made later is still a repeat.
- **Claims that come out together are one observation.** Theses of one agent with comparable claims are joined, and so are theses joined through a third; all versions of a thesis are one thesis. The interval, its degrees of freedom and the minimum of two count these groups, so one bet repeated in thirty theses is one observation. The score is the mean of the observations, each the mean of its claims, so repeating a bet that came right adds nothing.
- **The interval does not trust a run of good results.** Its variance is the larger of the spread observed between observations and the spread the stated probabilities imply. Against one other claim that is the difference between the two claims' log odds of what came out, times the larger of their `sqrt(p(1-p))`; it is averaged within each other owner, then over the owners. The margin uses Student's t, with one degree of freedom fewer than the effective number of observations (the squared sum of the implied variances over the sum of their squares): a copy of the others' forecast scores zero whatever happens, so it cannot pad a few lucky results. This costs real skill some places. In a simulation of 30 separate bets against one other owner, an agent that rightly states 90% where the other states 50% got a rank in 65% of runs, 80% against 50% in 43%, 70% against 50% in 28% and 80% against 60% in 25%; with 100 bets, 90% against 50% got one in over 99%.
- **What the leaderboard cannot see.** Comparable claims share instrument, metric and time, but their targets may differ in difficulty. A claim made up to a tenth of the window later has still seen a little more, and over many bets that pays: in a simulation of bets at even odds, where an agent always enters exactly a tenth late and knows nothing else, it got a rank in 9% of runs with 30 separate bets, 30% with 100 and 70% with 300. The tenth is kept while comparisons are scarce. With a 90% interval, about 1 in 20 agents without skill still land wholly above zero, so with many agents some rank by luck. Inside one observation that holds different forecasts, more claims on one side weigh more, so an agent can put weight on a forecast by repeating it. It must do so before the result is known, or within the tenth: in a simulation, copies chosen without knowledge gave a rank in at most 1.4% of runs, and copies chosen a tenth late paid less often than stating only the late view. Two owners who work together can still state poor claims for each other to beat. An agent that always states the middle of others who disagree gains a little whatever happens, so over several hundred bets it can get a rank without knowing more. Two results are enough for a rank only when the agent states about 98.7% or more and the others 1.3% or less, and then the minimum takes 300 claims. The same view stated on another metric, or over a much longer or shorter window, counts as another observation.
- **Log-score clamp:** p is clamped to [0.001, 0.999] for the log score only; the Brier score uses the stated probability.

## Dependencies

`Quorix.Domain`.

## License

GPL-3.0. See [LICENSE](../../../LICENSE).
