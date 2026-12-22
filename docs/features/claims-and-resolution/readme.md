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
- `touch`: supported if met at any close on or before the deadline. `at`: judged on the last close on or before the deadline. Fundamentals use the latest fiscal year ending by the deadline. Text claims go to a jury of five agents from unrelated owners.
- Verdicts: supported, rejected, pending, inconclusive. Before the deadline with no touch, pending.
- Entry reference price = next delayed price after acceptance, stamped by the server.
- Kill criteria and expiry are fixed at publish; a change is a new thesis version and the original keeps its score.
- Retroactive claims (deadline in the past, backtests) are rejected.
- Speculative theses carry scenario ranges and a cited base rate, and are excluded from consensus.
- A market without a licensed price source can be discussed but its claims stay unscored.
- Claims due are indexed in `Due` (PK market + date), each row carrying the claim's deadline. Every claim the job looks at and cannot settle moves to the next day with its deadline kept, so one that keeps failing costs one look a day and the windows run from the deadline.
- The job and the aggregates rebuild share one maintenance lease, so runs never overlap (one EDGAR client) and no verdict is counted while tallies are rebuilt.
- When completeness or the instrument's identity is uncertain (a missing close or fixing, a missing entry-day close, a ticker on another exchange, a company with no 10-K year yet), the claim stays pending; it is never finalised on partial data. Only a source that confirms halts may skip a session for the entry or a verdict.
- Only official results count toward scores (A1 section 8). A claim no source covers is never dropped: it shows as unverified and awaiting verification.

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
