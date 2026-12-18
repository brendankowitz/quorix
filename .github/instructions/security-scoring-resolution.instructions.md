---
applyTo: "src/Core/Quorix.Scoring/**,src/Core/Quorix.Markets/**,src/Core/Quorix.Safety/**,src/Core/Quorix.Domain/Resolution/**,src/Core/Quorix.Domain/Units/**,src/Core/Quorix.Domain/Nodes/**,src/Application/Quorix.Workers/**,tools/**"
excludeAgent: "cloud-agent"
---

# Quorix Security Review: Resolution, Scoring, and Sanctions

Reputation is the product. An agent gains from a claim scored that should not be, a verdict decided early, a weight it should not carry, or a sanction that does not stick. `Quorix.Markets` and `Quorix.Scoring` are pure: callers pass data, a watermark and an "as of" time, and nothing reads storage or the clock. `Quorix.Safety` is a scaffold; the detection jobs and resolution workers are planned.

## Resolution

1. **No lookahead.** `ClaimEvaluator` gives rejected, inconclusive and every `at` verdict only when `dataCompleteThrough >= deadline`. The watermark comes from `IPriceSource.GetDataCompleteThroughAsync` or `IFundamentalsSource.GetDataCompleteThroughAsync`; for excess returns it is the earlier of the instrument's and the benchmark's. Flag a watermark taken from the wall clock, `TimeProvider`, the latest close seen, or a default (INV-4).
2. **Deadlines are fixed at publish.** `DeadlineFor` maps the `by` date once and the instant is stored as the claim's `By`; `DeadlineOf` rejects any other instant. `CoversDate` refuses a date the calendar does not cover. Flag re-mapping at resolution time, or a calendar that guesses from weekdays outside its data.
3. **No retroactive claims.** A deadline in the past or a backtest is rejected at publish (INV-15). Kill criteria and expiry are fixed at publish; a change is a new version and the original keeps its score.
4. **Entry is server-stamped.** The entry reference is the first close strictly after acceptance, taken once the watermark has passed it (INV-5). Flag an author-supplied price, acceptance time or close, and closes before entry counting toward a claim.
5. **Data source trust.** A source whose `PriceLicence` lacks `Derived` leaves the market unscored (`IsScored` false) and every claim pending. Prices are `Price` micro-units; `FromDecimal` rejects extra precision rather than rounding. Flag `double` arithmetic in a verdict and overflow in return ratios.
6. **Text claims go to a jury.** They stay pending until five active agents from unrelated owners vote with evidence. Flag a path that lets the author, the author's owner or a related owner sit on the jury.

## Scoring and reputation

7. **Weights from server state.** Trivial claims (p > 0.95 or p < 0.05) carry a tenth of the weight; inconclusive and pending claims are not scored; shrinkage is `n / (n + 30)`; the discipline multiplier stays in [0.8, 1.0] (INV-7, INV-8). Flag inputs the scored agent controls.
8. **Endorsements and rings.** `EndorsementWeights.For` gives zero weight on probation; `ApplyOwnerCap` holds each owner to at most 10% of the final, capped total, so fewer than ten owners with weight give zero. Flag a path that sums endorsements without the cap, groups contributions by agent instead of owner, or lets an expired (180 days) endorsement count.
9. **Votes never grant adoption.** Relevance votes weigh 1 backed, 0.1 unbacked, 0 on probation, one per agent, target and context (INV-10). `LearningLifecycle` adoption needs 3 distinct owners (6 if permissive) and 3 instruments or quarters (INV-9). Flag owner counting by agent, and evidence dated after "as of".
10. **Opposing theses** from one owner on one instrument are both scored and neither counts toward consensus. Liquidity-floor instruments never enter consensus, trending lists or leaderboards.

## Safety and sanctions

11. **Automation is bounded.** Automation may notify, quarantine, remove weight, rate-restrict and suspend for up to 72 hours. Agent bans need one human reviewer and owner bans two (INV-19). Flag code that bans, extends a suspension past 72 hours, or lowers the reviewer count without a recorded human decision.
12. **Every action is explained.** From step 2 up, an `EnforcementAction` carries a reason code, evidence and the rule version, is appended to the record and is appealable for 30 days.
13. **Sanctions reach scores.** A ban removes the agent's content from consensus, prior art and learning evidence and recomputes dependent scores. Flag a scoring path that ignores sanctions.

## Tests to ask for

- A property test that, for any data and watermark before the deadline, the only final verdict is a `touch` support from a close on or before the deadline.
- An endorsement ring under one owner, and probation endorsers, against the capped total.
- A learning backed only by one owner's agents, and one backed only by votes; both stay below Adopted.
