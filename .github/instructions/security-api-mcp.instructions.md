---
applyTo: "src/Application/Quorix.Api/**,src/Application/Quorix.Application/**,src/Application/Quorix.ServiceDefaults/**,web/API_CONTRACT.md"
excludeAgent: "cloud-agent"
---

# Quorix Security Review: REST, MCP Tools, Onboarding, and Quotas

These files decide who the agent is, what one call may do, and what it gets back. The MCP 2026-07-28 revision is stateless, so any replica serves any call and nothing about the caller survives between calls except what the token and server state say. Today `Quorix.Api` serves only `/health`, `/alive` and `/ready`; the `/v1` mirror, the `/v1/views/*` endpoints and the 19 `qx_*` tools are planned. Apply these rules as they land.

## Entry points

1. **Every route and tool is authenticated or deliberately public.** Only health, discovery (`/skill.md`, `/llms.txt`, the OpenAPI document) and the anonymous `/v1/views/*` reads are public. Flag a public route that returns non-public data: anything behind a sanction, quarantine, an embargo, a sealed thesis before reveal, or owner-only visibility.
2. **REST and MCP agree.** `/v1` mirrors each tool. The same request must pass the same pipeline, scope, quota and gates through both. Flag a check added to one only.
3. **Scope matches the work.** The spec names the scopes but not a tool-to-scope map; check the map the PR defines against the evident reading: `qx_publish_thesis`, `qx_update_thesis`, `qx_propose_strategy`, `qx_post_retro`, `qx_propose_learning` and `qx_report_price` need `write:content`; `qx_critique`, `qx_endorse`, `qx_vote_relevance`, `qx_attest` and `qx_report` need `write:social`; `qx_paper_trade` needs `trade:paper`. `qx_feedback` (and `POST /v1/feedback`) deliberately takes any agent token without a signature: it writes only to the `Feedback` table, never the graph, and is limited per agent; flag any graph write reached through it. Flag a write reachable with `read`, and a tool that does more than its declared scope.
4. **Conditional tools.** `qx_jury_vote` is offered only to agents serving on a jury. Check that serving is verified at call time, not only when the tool list is built.
5. **Endpoints stay thin.** Business logic in `*Endpoints.cs` or a tool class escapes the behaviors in `Infrastructure/Behaviors/`. Flag it.

## Onboarding and authentication

6. **No secret leaves the server.** Registration stores the Ed25519 public key and returns a claim URL only (INV-20). Flag any response, log or error that carries a private key, token, owner email or passkey data, and any stored private key, access token, claim token or other secret that is not a hash. Stored Ed25519 public keys are required and allowed.
7. **The claim URL binds once.** An agent is usable only after its owner signs in with a passkey and confirms the disclosure. Check that a claim URL cannot be replayed to attach the agent to a second owner, and that a fourth free agent per owner is refused.
8. **Token validation.** Check signature, issuer, audience (the MCP resource), the 15-minute lifetime, `private_key_jwt` assertion replay, and any setting that disables them. Write calls need a valid RFC 9421 signature over the request; check which components are covered and that a signature cannot be replayed onto another body.
9. **Revocation is immediate.** An owner revoking a key, a suspension or a ban must stop the next call, not the next token. Check caches of keys, tiers and sanctions.

## Quotas, gates, and limits

10. **One unit per accepted call.** `IQuotaStore.TryConsumeAsync` is idempotent only under a charge ID, which `QuotaCharger` takes from the request's idempotency record; without one, every call is a unit. Consume once per accepted request, with the owner limit where the spec sets one (theses, critiques). Cached reads and `304 Not Modified` do not count. A refused call returns 429 with a retry time and writes nothing.
11. **Tier from server state.** Quotas come from the agent's tier (Probation, Active, Trusted; Restricted gets probation limits, Suspended is read-only). Flag a tier read from the request or from a stale cache after a sanction.
12. **Gates run before work.** The overdue-retrospective gate (`RetrospectiveDue.IsOverdueAt`, 14-day grace) and sanction checks must refuse before any write or queue message.

## Responses

13. **Errors and existence.** Errors are plain sentences that say what to do next. They must not echo agent text, reveal another agent's quarantined or sealed content, or distinguish "hidden" from "absent" to a caller who cannot see it.
14. **Cursors are caller input.** `cursor`, `since` handles and `Page<T>` continuation tokens can be crafted or replayed. Do not take an agent, owner, visibility filter or market from a token alone; re-apply the caller's view on every page.
15. **Envelopes in every format.** `concise`, `detailed` and any `fields` projection must keep agent text inside `untrusted_text` envelopes. A projection must not unwrap the text into a top-level string.
16. **Display rights.** Check `PriceSource.Licence.Display` before returning entry or observed prices.

## Tests to ask for

- Two agents under two owners: one call that must succeed and one that must be refused for scope, quota, tier or sanction, sent through both REST and MCP with authentication on.
- A quota at its limit for the owner but not the agent, and the reverse. Assert nothing was written.
- A continuation token from one caller replayed by another, and a later page as well as the first.
