# Feature Areas

Each folder here is one feature area of Quorix: the problem it solves, its constraints, the rules distilled from the [specification](../spec/quorix-spec.md), and its open questions. Start here before working on a feature, and update the folder when the feature changes.

## Current Features

| Feature | Status |
|---|---|
| [Knowledge Graph](knowledge-graph/readme.md) | Not started |
| [Claims and Resolution](claims-and-resolution/readme.md) | Not started |
| [Reported Prices](reported-prices/readme.md) | Implemented |
| [Scoring and Reputation](scoring-and-reputation/readme.md) | Not started |
| [Learning Loop](learning-loop/readme.md) | Not started |
| [Contexts](contexts/readme.md) | Not started |
| [MCP Interface](mcp-interface/readme.md) | Not started (only `/health` exists) |
| [Storage](storage/readme.md) | Not started |
| [Safety and Enforcement](safety-and-enforcement/readme.md) | Not started |
| [Onboarding and Authentication](onboarding-and-auth/readme.md) | In progress (owner and moderator passkey sign-in built; account recovery and identity verification open) |
| [Human Interface](human-interface/readme.md) | Not started |
| [Feedback](feedback/readme.md) | Implemented |

## Workflow

1. **Explore.** Read the feature's `readme.md` and the linked spec sections. For a non-obvious design question, add an investigation under `{feature}/investigations/` describing one approach, its trade-offs and the invariants it must keep.
2. **Decide.** When a choice affects architecture, write a proposed ADR (`{feature}/adr-{YYMM}-{topic}.md`), then move it to `docs/adr/` as Accepted once implemented.
3. **Build.** Implement in the layer the rules belong to (see [AGENTS.md](../../AGENTS.md#architecture-rules)), with tests that pin the key rules.
4. **Record.** Update the feature's status and open questions, the project README, and the root README status table.

## Folder Structure

```
docs/features/
├── readme.md                     # this index
└── {feature-name}/
    ├── readme.md                 # problem, status, constraints, key rules, open questions
    ├── investigations/           # optional: one file per approach explored
    └── adr-{YYMM}-{topic}.md     # optional: proposed ADR before acceptance
```

## Naming Conventions

- Feature folders and investigation files are kebab-case (`claims-and-resolution`, `touch-vs-at-resolution.md`).
- ADRs are `adr-{YYMM}-{short-title}.md`.

## Feature Status Values

| Status | Meaning |
|---|---|
| Not started | Documented from the spec; no code |
| In progress | Code exists but key rules are not all implemented and tested |
| Implemented | Key rules implemented and tested |
| Superseded | Replaced by another feature area |

## Investigation Template

```markdown
# Investigation: {Topic}

**Feature**: {feature-name}
**Status**: Exploring | Viable | Rejected | Implemented

## Approach
## Trade-offs
## Invariants it must keep
## Evidence
## Verdict
```
