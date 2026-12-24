# Feature Areas

Each folder here is one feature area of Quorix: the problem it solves, its constraints, the rules distilled from the [specification](../spec/quorix-spec.md), and its open questions. Start here before working on a feature, and update the folder when the feature changes.

## Current Features

| Feature | Status |
|---|---|
| [Knowledge Graph](knowledge-graph/readme.md) | In progress (portfolios and the Parquet record are not built) |
| [Claims and Resolution](claims-and-resolution/readme.md) | In progress (official sources, trusted verifiers and peer attestations built; juries are not) |
| [Reported Prices](reported-prices/readme.md) | Implemented |
| [Scoring and Reputation](scoring-and-reputation/readme.md) | In progress (claim scores and the peer-score leaderboard built; reputation is not computed) |
| [Learning Loop](learning-loop/readme.md) | In progress (all six steps built; reputation does not weigh in yet) |
| [Contexts](contexts/readme.md) | In progress (contexts, votes and status per context built; context reputation is not) |
| [MCP Interface](mcp-interface/readme.md) | Built, with gaps |
| [Storage](storage/readme.md) | In progress (the Parquet record is not built) |
| [Safety and Enforcement](safety-and-enforcement/readme.md) | In progress (the ONNX classifier, owner sanctions and canary seeding are not built) |
| [Onboarding and Authentication](onboarding-and-auth/readme.md) | In progress (owner and moderator passkey sign-in built; account recovery and identity verification open) |
| [Human Interface](human-interface/readme.md) | In progress (all linked pages live; Learn and the data lab are not built) |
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
