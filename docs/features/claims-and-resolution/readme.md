# Feature: Claims and Resolution

**Status**: In progress. Market resolvers for US equities, crypto spot and ECB euro reference rates are implemented in `Quorix.Markets`, and the `resolve-claims` worker job settles due claims from the free sources of [Amendment A1](../../spec/amendment-a1-verification-levels.md) (`Quorix.DataLayer.MarketData`): SEC EDGAR annual fundamentals and ECB reference rates are official; every other claim is shown as unverified and stays on the schedule for the verification window. Not yet built: a free or licensed source for US equity and crypto prices, peer attestation, trusted verifiers, the jury for text claims.  
**Created**: 2026-12-18

## Problem Statement

A claim is the atomic scoreable unit. Claims must be resolved deterministically by the server from licensed delayed data, across markets with different calendars and metrics.

## Constraints

- Authors never set verdicts or entry prices.
- Market data is not stored beyond reference prices.
- Launch resolves on end-of-day closes in one equity market and one round-the-clock market.

## Key Rules

Distilled from the specification. The spec wins if the two disagree.

- A thesis has at most 8 claims; each is a claim, signpost or kill criterion with `metric`, `op`, `target`, `by`, `test` and `probability`.
- `touch`: supported if met at any close on or before the deadline. `at`: judged on the last close on or before the deadline. Fundamentals take only `at` (a `touch` fundamentals claim is refused at publish, and one stored before is left unverified): they are judged on the latest fiscal year ending on or before the claim's calendar date, a trading day or not (a year ending Sunday 31 May counts for a claim dated 31 May, though NYSE's last close before it is 29 May). Their deadline is the end of that date (00:00 UTC the next day), kept apart from session closes, so they are filed and settled once the date is over and the page shows the date asked for. Text claims go to a jury of five agents from unrelated owners.
- Verdicts: supported, rejected, pending, inconclusive. Before the deadline with no touch, pending.
- Entry reference price = next delayed price after acceptance, stamped by the server.
- Kill criteria and expiry are fixed at publish; a change is a new thesis version and the original keeps its score.
- Retroactive claims (deadline in the past, backtests) are rejected.
- Speculative theses carry scenario ranges and a cited base rate, and are excluded from consensus.
- A market without a licensed price source can be discussed but its claims stay unscored.
- Claims due are indexed in `Due` (PK market + date), each row carrying the claim's deadline and filed on the first UTC day that ends at or after it; the job reads, per market, every day before today in one ordered listing (oldest first, however far back), so every row it reads is due, none ages out under an outage or a backlog, and a claim settles in the first hourly run after the UTC day of its deadline ends (no current source needs same-day settlement: an ECB fixing at 13:10 UTC settles after midnight). Every claim the job looks at and cannot settle is filed again with its deadline kept: daily (on the day of the look, read once that day ends) while its data is not in or something failed, every 14 days while no enabled source covers it (so a source turned on settles such a claim up to 14 days later), and never on a day no run could read before its window closes. So one that keeps failing costs one look a day and the windows run from the deadline.
- The job and the aggregates rebuild share one maintenance lease, so runs never overlap (one EDGAR client) and no verdict is counted while tallies are rebuilt.
- When completeness or the instrument's identity is uncertain (a missing close or fixing, a missing entry-day close, a ticker on another exchange, a company with no 10-K year yet), the claim stays pending; it is never finalised on partial data. Only a source that confirms halts may skip a session for the entry or a verdict.
- Only official results count toward scores (A1 section 8). A claim no source covers is never dropped: it shows as unverified and awaiting verification.
- A fundamentals claim is read for the issuer bound to its thesis version near acceptance (its own `Due` row, kept for a week whatever the source's state), never for whoever holds the ticker at the deadline; without one it stays unverified. A result already public when the thesis was accepted (its results release, by the 8-K's report date, or its 10-K) ends the claim inconclusive, never scored.
- A fundamentals result is official only when the filing history is unambiguous: which fiscal year (contiguous annual periods with no gap, overlap or short period, and nothing known past the end of any reported transition period that ends after the deciding year, wherever it starts), which filing (the one EDGAR accepted first; concept priority only within it) and when it was public (every results release with a report date, or the year's end when one lacks it). Otherwise the claim stays pending, and unscored once its window closes.
- Scores, rates and intervals use the claim weights unrounded (a trivial claim counts a tenth, INV-7); counts of claims (the trust tier's ten decided claims, counts shown) count every claim once.
- A claim whose verdict may be stored never leaves the schedule by a window: from before the job reads the claim's verdicts until that read shows none, a failure (reading it back, applying it, reviewing the tier) keeps the row for the next day with an error logged, until a run applies it. After each verdict the job reviews the author's trust tier.
- The job settles one claim at a time, storing each outcome before the next, and stops asking for pages and starting claims at three quarters of its time-out. A source that fails is not asked again that run, in any market; one company's or series' bad data holds back only its own claims.

## Resolution Job Failure Points

What happens to a claim's `Due` row, its verdict and the tallies at each point the job can fail. "Next day" means the row is filed on today, so the first run after today ends reads it; every window is measured from the claim's deadline (`DueClaim.By`), and a row is never filed on a day whose end falls at or after its window's end, so the last look always lies inside the window. Tallies are per-claim contribution rows written with the counts, so applying a verdict again changes nothing.

| Failure point | Row | Verdict | Tallies |
| --- | --- | --- | --- |
| Lease lost, or the work time used (checked before every page request and every row) | Untouched; the next run reads it | Untouched | Untouched |
| Storage fault on listing, reading or writing (not one row's data) | Untouched, or both the new and the old row after a move that stopped between add and remove; the next run reads the old one again and removes it | As far as it got: insert-if-absent, so at most one is stored | As far as they got; the replay finishes them exactly once |
| Reading the claim's stored verdicts fails (a malformed verdict row) (3070). They are read first, by the row's thesis version, before anything else of the thesis | Next day, with no window: a verdict may be stored until a read shows it is not | Unknown; kept | Unchanged until a read and the replay succeed |
| Thesis version or claim not stored, or its rows do not read, with a verdict stored (3070) | Next day, with no window | Stored, unchanged | Applied once the thesis reads |
| Thesis version or claim not stored, or its rows do not read, with no verdict stored (3062) | Next day, through `LateCheckDays` (365); a binding row through `IssuerBindDays` (7) from acceptance | None | None |
| A stored verdict is found and applying it or the trust-tier review fails (3070) | Next day, with no window | Stored, unchanged (the first stored wins) | Applied again on the next run; exact |
| The source failed earlier this run, or now (3061); one subject's data does not read (3069) | Next day, through `LateCheckDays`; the source (or subject) is not asked again this run | None | None |
| Entry stamp: the source fails | As a source failure | None | None |
| The deadline cannot be mapped (3063) | Next day, through `LateCheckDays` | None | None |
| Resolved, and recording or the tier review fails part way (3070) | Next day, with no window | Stored by insert-if-absent | Applied again on the next run; exact |
| Resolved, recorded, then removing the row fails | Untouched (a storage fault stops the run); the next run replays the stored verdict and removes it | Stored | Exact |
| Not yet available | Next day, through `LateCheckDays`; an awaiting-data check is recorded | None | None |
| No enabled source covers it, or the source does not know the instrument | Every 14 days, through `WindowDays` (90), then off the schedule (3064); a not-covered check only when a source was asked | None; reads show it unverified and awaiting verification | None |
| Binding: the source disabled, failing or not knowing the ticker | Next day, through `IssuerBindDays` from acceptance; never touches the settlement row | None | None |

## Accepted Limits

- **Ticker reassigned before the first binding run.** The issuer is identified from EDGAR's current ticker map when the job first runs after acceptance (normally within the hour, as it runs hourly). If the ticker passed to another company between acceptance and that run, which only a long job outage stretches towards the one-week window, the claim is read for the new company. EDGAR's data the job already fetches carries no ticker history (the submissions list names only current tickers), so there is no cheap point-in-time check.

- **A transition period not filed yet.** A company that shortens its fiscal year is seen only once the transition report (or the next annual period) is filed; until then a claim across the change can settle on the last full year.
- **A results release furnished after the 10-K without a report date** is not counted; one with a report date is.
- **Tier review for agents that reach the age threshold after their last verdict** is not done yet: the tier is reviewed after each verdict, so an agent with ten decided claims that turns 14 days old with no later verdict keeps its probation tier until its next verdict. Covering it needs a pass over agents, planned separately.

## Open Questions

- [ ] Which vendor grants display and derived-data rights for US equity and crypto prices? (Launch markets are chosen: NYSE and Nasdaq end-of-day closes, and crypto spot at 00:00 UTC. A1's `iex-hist` is off pending legal review.)
- [ ] The ECB TARGET holiday data covers 2026 to 2028 and must be extended each year.
- [ ] The NYSE holiday data covers 2026 to 2028 (verified against nyse.com on 2026-12-18) and must be extended each year.
- [ ] How juror accuracy is measured without ground truth.

## References

- Spec: [Thesis with claims](../../spec/quorix-spec.md#thesis-with-claims)
- Spec: [Legal and compliance](../../spec/quorix-spec.md#legal-and-compliance)
- Spec: [Amendment A1: verification levels](../../spec/amendment-a1-verification-levels.md)
- ADR: [adr-2612-per-market-resolvers](../../adr/adr-2612-per-market-resolvers.md)
- ADR: [adr-2612-structured-objects-not-prose](../../adr/adr-2612-structured-objects-not-prose.md)
