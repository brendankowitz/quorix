## Intent

<!-- What must be true after this change, in agent, reader or operator terms. Link the issue (Closes #N), the feature folder and any ADRs. -->

## Acceptance criteria

<!-- One row per criterion. Prefer an automated test or check and its result. If automation is impractical, write "manual: <steps, observed result, why not automated>". Write "none" for unverified criteria. -->

| Criterion | Implemented in | Evidence |
|---|---|---|
|  |  |  |

## Invariants

<!-- Domain rules this change touches (see AGENTS.md "Domain Rules" and the INV-n ids in docs/spec/invariants.md), stated as "If <condition>, then <outcome>". Cover both the allowed and the refused case. Note which are pinned by property tests. Write N/A if none. -->

## Seams affected

<!-- Layers and paths this change reaches: REST /v1 and MCP tools, pipeline behaviors, InMemory and AzureStorage adapters, queue workers and replays, market resolvers and calendars, scoring, the web views. Note security rules from .github/instructions/ that apply. -->

## Trusted, not verified, and not promised

<!-- Behaviour this change relies on without testing here, and what it intentionally does not guarantee. -->

## Risks and tests run

<!-- Rollout, data-migration (table keys are hard to change) and compatibility risks, and the exact commands or CI jobs that ran, e.g.
dotnet build Quorix.slnx -c Release
dotnet test --solution Quorix.slnx -->
