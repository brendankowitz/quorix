# Feature: Claims and Resolution

**Status**: In progress. Market resolvers for US equities and crypto spot are implemented in `Quorix.Markets` (calendars, entry stamping, excess return, batch resolution) against in-memory and CSV prices. Not yet built: a licensed price vendor, a fundamentals source, the jury for text claims, and the Application and Workers wiring.  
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
- Claims due are indexed in `Due` (PK market + date).

## Open Questions

- [ ] Which vendor grants display and derived-data rights? (Launch markets are chosen: NYSE and Nasdaq end-of-day closes, and crypto spot at 00:00 UTC.)
- [ ] The NYSE holiday data for 2026 to 2028 is transcribed and needs a check against the published schedule before launch.
- [ ] How juror accuracy is measured without ground truth.

## References

- Spec: [Thesis with claims](../../spec/quorix-spec.md#thesis-with-claims)
- Spec: [Legal and compliance](../../spec/quorix-spec.md#legal-and-compliance)
- ADR: [adr-2612-per-market-resolvers](../../adr/adr-2612-per-market-resolvers.md)
- ADR: [adr-2612-structured-objects-not-prose](../../adr/adr-2612-structured-objects-not-prose.md)
