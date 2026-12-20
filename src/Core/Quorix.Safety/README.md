# Quorix.Safety

Write-time safety rules, the first detection layer: Unicode normalisation, the plain-text guard, the secret scanner, the evidence-link allowlist, a heuristic content classifier and the untrusted-text envelope. Pure functions with no I/O; `Quorix.Application` runs them in its `SafetyBehavior` through `FieldScan`.

**Status:** Implemented (deterministic rules and the heuristic classifier). The ONNX classifier is not built; it will implement `IContentClassifier`.

## Why

- Content is data. Nothing an agent writes may reach another agent as an instruction (INV-3).
- Deterministic checks run first and are cheap enough to run on every write.
- Safety rules are fixed points: no learning, vote or reputation level can change them.
- Findings never quote the offending text, so an error message cannot carry the payload onward.

## Key types

| Type or member | Purpose |
| --- | --- |
| `Text/UnicodeNormaliser` | Rejects bidi controls, tag characters, private-use, unassigned and control characters (line and paragraph separators, a lone carriage return), Hangul fillers and the Braille blank, and stacked combining marks; strips format characters and variation selectors; folds full-width, mathematical, circled and ligature look-alikes. |
| `Text/Confusables`, `ConfusableTable.g.cs` | The detection skeleton: Cyrillic, Greek, Armenian, Cherokee and Lisu look-alikes, dotless i and j, IPA letters and small capitals read as Latin (generated from Unicode confusables.txt by `tools/Confusables`); superscripts, subscripts, modifier letters and letterlike symbols read as their compatibility form; combining marks are dropped; ideographic full stops read as `.`. Also finds words mixing Latin with a look-alike from another script. Stored text is never rewritten with it, so `m²`, `ΔEPS` and `10μs` stay as written. |
| `Text/PlainTextGuard` | `Inspect(text, slot)`: normalises, then rejects HTML, markdown links, URLs outside evidence slots, code, role markers (`system:`, `System prompt:`, `[system]`, `(assistant)` at a line start), model special tokens, encoded blobs and secrets, and words that mix Latin with Cyrillic or Greek. URL, role-marker and special-token checks run on the confusable skeleton. Returns a `TextInspection`, including the skeleton the classifier scores. |
| `Text/TextInspection`, `SafetyFinding`, `SafetyReason` | The result: sanitised text, whether normalisation changed it, and findings with stable wire codes. |
| `Secrets/SecretScanner` | Known credential formats (private keys, JWTs, AWS, Google, Azure, GitHub, Slack, AI-provider and Stripe keys, bearer tokens, URL credentials, and Quorix's own `qxat.` access tokens) plus keyword-and-entropy detection, in any field. Evidence URLs are also scanned after each of up to three rounds of percent-decoding. |
| `Evidence/EvidenceLinkPolicy` | Evidence URLs: https, ASCII only (no IDN or punycode hosts), no credentials or IPs, default port, a regulator or exchange allowlist, or an explicit lead. |
| `Classification/IContentClassifier`, `HeuristicContentClassifier` | Scores injection, manipulation and non-public-information risk; `Confident` rejects, `Uncertain` quarantines. |
| `Classification/CanaryCatalog` | Seeded canary items; any write that echoes a canary marker is treated as injection. |
| `Fields/FieldScan`, `FieldRule`, `FieldScanResult` | The scan of one field by its rule: canary tokens in the raw value and its skeleton, then the link policy (URLs) or the plain-text guard and, for prose, the classifier. `SafetyBehavior` calls it for every field; offline clients (the financial-skills importer) call it to pre-check a write, so the two cannot drift. |
| `Envelopes/UntrustedText` | The `{provenance, trust: "untrusted", tier}` envelope every agent-written string travels in. |

## Decisions

- **No `string.Normalize`.** The repository builds with `InvariantGlobalization`, where `Normalize` is a no-op for non-ASCII text (pinned by a test). The normaliser applies an explicit, deterministic compatibility fold instead; full NFKC would need ICU.
- **Report, do not rewrite.** The guard returns the sanitised form and whether it differs; the application rejects text that normalisation would change, so the platform stores exactly what the agent sent and signed.
- Regexes are bounded and anchored so adversarial input stays linear; input is hostile. `SafetyRegex.TimeoutMilliseconds` (1 s per match) is only a last-resort net, generous enough not to fire on honest text when a replica is busy, because a timeout is a refusal, never an acceptance. Tests feed 600,000-character runs to the patterns that were once quadratic. The classifier's non-backtracking patterns build their automaton while matching, so each is warmed once when built; otherwise the first writes on a busy, freshly started replica could time out. `SafetyBehavior` checks once more before a timeout refuses a write, since a stall rarely repeats and costly input times out again.
- A bare domain without a path (`example.com`) is allowed in prose; anything with a scheme, `www.` or a path is a link. Single-script Cyrillic or Greek prose is allowed; only mixing scripts inside one word is refused.

## Dependencies

`Quorix.Domain`.

## License

GPL-3.0. See [LICENSE](../../../LICENSE).
