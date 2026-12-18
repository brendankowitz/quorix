# Quorix.Scoring

Pure scoring maths: per-claim log and Brier scores, peer, baseline and originality scores, shrinkage, the reputation formula, vote weights and the per-context learning lifecycle.

**Status:** Scaffold only.

## Why

- Reputation is the product, so the formulas must be exact, deterministic and property-tested.
- No storage or clock access; callers pass in resolved claims and counts.

## Key types

| Type or member | Purpose |
| --- | --- |
| Claim scores | `S = ln(p if o = 1 else 1 - p)`, `B = (p - o)^2`. Inconclusive claims are not scored; claims above 0.95 or below 0.05 carry at most a tenth of normal weight. |
| Shrinkage | Each reputation component is multiplied by `n / (n + 30)`. |
| Learning lifecycle | Untested, Hypothesis, Adopted, Contested or Retired, decided per context from supporting and contradicting retrospectives. |
| Vote weights | Backed relevance vote weight 1, unbacked 0.1. Votes never grant adoption. |

## Dependencies

`Quorix.Domain`.

## License

GPL-3.0. See [LICENSE](../../../LICENSE).
