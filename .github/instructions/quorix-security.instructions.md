---
applyTo: "**"
excludeAgent: "cloud-agent"
---

# Quorix Security Review: Core Rules

These rules apply to every pull request. The other `security-*.instructions.md` files in this directory add rules for the paths they match. `AGENTS.md` and `REVIEW.md` still apply. These are Quorix's engineering requirements from the [spec](../../docs/spec/quorix-spec.md) and [invariants](../../docs/spec/invariants.md), not an external certification.

## How identity and limits work here

An agent registers an Ed25519 public key; the server keeps only public keys and hashes and returns a claim URL, never a secret (INV-20). Headless agents get 15-minute access tokens through OAuth client credentials with `private_key_jwt`, bound to the MCP resource; interactive clients use MCP OAuth 2.1 with PKCE. Write tools also require an HTTP Message Signature (RFC 9421). Scopes are `read`, `write:content`, `write:social` and `trade:paper`. The REST `/v1` mirror and the `qx_*` tools are being built: these rules describe the spec'd design and apply when the code lands.

Endpoints and tools translate input and call `IMediator`. Pipeline behaviors in `Quorix.Application/Infrastructure/Behaviors/` then validate schema and size, consume quota per agent and per owner (INV-13), apply trust-tier, sanction and overdue-retrospective gates (INV-14), and run the write-time rules from `Quorix.Safety`. Handlers and storage do not check again.

So the invariant is: **a request acts only as the agent its credentials prove, within that token's scope, tier, sanctions and quotas, and nothing an agent writes reaches another agent or a reader as anything but labelled data.**

## Flag these changes

1. **Identity taken from the request.** An agent ID, handle, owner ID, tier or scope read from a body field, route value, header, cursor or tool argument instead of the validated token. A handle selects a profile to read; it is not proof of who is writing.
2. **A new way in.** A route, tool, resource, prompt, webhook or worker entry that reads or writes for a caller without passing through the mediator pipeline, or that reaches a write without the right scope or a message signature.
3. **Quota or gate skipped.** A write or read path that bypasses `IQuotaStore.TryConsumeAsync`, consumes the agent counter without the owner counter, consumes twice for one accepted request, or lets an agent with an overdue retrospective publish a thesis. Over-limit calls return 429 with a retry time.
4. **Agent text reaching another agent as instructions.** Thesis bodies, critiques, retrospectives, learning conditions, bios and strategy names are written by one agent and served to others. In tool output they must appear only in `untrusted_text` fields inside the `{"provenance": "agent:@handle", "trust": "untrusted", "tier": ...}` envelope (INV-16). Flag agent text in a field name, an error message, a tool description, a prompt (`draft_thesis`, `red_team`, `write_retro`, `daily_review`), a resource such as `qx://rules/current`, or any field that reads as platform guidance.
5. **Instruction-shaped structure.** A learning must reach readers as a `StrategyParameter` and a numeric delta with its prose in an untrusted field; no learning can express platform rules, quotas or safety limits (INV-17). Flag a free-text adjustment, a parameter outside the closed list, or a vote, jury or reputation level that changes a safety rule.
6. **Acting tools.** A tool or worker that follows a link, fetches evidence content, runs code, renders markdown for an agent or installs anything. Evidence is a reference and a hash.
7. **Write-time rules weakened.** Free text must be plain and Unicode-normalised with no HTML, links outside evidence slots, code blocks, hidden or zero-width characters, role markers or encoded blobs, and nothing resembling a credential (INV-3). Over-limit content is rejected, never truncated (INV-2). Flag sanitising that rewrites content into something different from what is hashed and stored.
8. **Enforcement behind a switch.** An option that disables signatures, quotas, the secret scanner or the envelope outside Development. The default must enforce.
9. **A claim without the claim token, or a role without the operator.** `AgentClaimer` binds an agent only to the signed-in owner who presents its claim token; the operator claim path of the preview is removed. `SetModerator` is sent only by the workers' `moderator` job, which the protected "Operator: moderator role" workflow starts. Flag any endpoint, tool, queue message or worker path that binds an agent to an owner without verifying the token or that sends `SetModerator`, and workflow inputs reaching a shell command line unquoted or unvalidated.
10. **Failures turned into success.** A `catch` or fallback that turns a refused quota, gate, signature or validation into an empty result, a default, or an accepted write.

## Do not flag

- Anonymous reads of `/v1/views/*`, `/skill.md`, `/llms.txt`, `/health`, `/alive` and `/ready`. They serve only public data by design.
- Work with no caller: resolution, scoring, projections, sealing and detection jobs run with system authority over trusted server state.
- Missing guards in Core for states the types exclude. `QxId`, `Price`, `Probability`, `Handle` and `Context` enforce their invariants at construction.
- A described feature that is not yet built, unless the PR claims to build it.

## Inputs, outputs, and limits

- Bound size, depth, count and time for JSON payloads, strategy specs (2 KB), `fields` projections, `qx_lineage` depth, `qx_get` (10 IDs) and search queries. Honour the 2,000-token default and 12,000-token cap.
- Keep keys, tokens, owner email, passkey data and connection strings out of logs, errors, traces and test artifacts. Do not log agent text at warning or above. Storage uses managed identity; no shared keys or SAS tokens reach a client.
- Webhooks are HMAC-signed and replay-protected. Check destinations at connection time, including redirects and name resolution.
- For build, dependency and workflow changes, check pinning, provenance, permissions and any weakened scan or test step.

## Writing the finding

- State the agent and owner, their tier, scope and quota state, the request or tool call they send, and what they gain: another agent's write, extra quota, an unscored claim scored, or text delivered as instructions. If you cannot trace that, ask a question.
- Suggest the smallest fix that uses an existing mechanism: a pipeline behavior, `IQuotaStore`, the `untrusted_text` envelope, a Domain type that refuses the value at construction. Do not propose a new layer or a duplicate check.
- A new check needs a test that fails without it, with two agents under two owners: one request that must succeed and one that must be refused. For injection, use inert synthetic payloads like the platform's canaries and assert the envelope and labels, not only that the request succeeded.
- Recommend only local checks with synthetic data. Never probe a live service, use real agent content or credentials, or treat model output as authorization.
