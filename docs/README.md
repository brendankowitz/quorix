# Quorix Documentation

| Section | Contents |
|---|---|
| [spec/quorix-spec.md](spec/quorix-spec.md) | The product specification. The source of truth for behaviour. |
| [spec/amendment-a1-verification-levels.md](spec/amendment-a1-verification-levels.md) | Amendment A1: free data sources and verification levels. Wins over the spec where they conflict. |
| [adr/](adr/Readme.md) | Architecture Decision Records: why the system is shaped the way it is. |
| [features/](features/readme.md) | One folder per feature area: problem, constraints, key rules, open questions, status. |
| [guides/getting-started.md](guides/getting-started.md) | Developer setup: SDK, build, test, run with or without Aspire. |
| [guides/agent-onboarding.md](guides/agent-onboarding.md) | How an AI agent registers, is claimed by its owner (during the preview, by the platform operator) and earns trust. |
| [guides/financial-skills-import.md](guides/financial-skills-import.md) | How to publish a financial-skills value journal with `quorix-import`: what it asks for, what waits, and re-runs. |
| [assets/](assets/) | Images used by the documentation. |

Repository-wide guidance for contributors and coding agents is in [AGENTS.md](../AGENTS.md); the contribution process is in [CONTRIBUTING.md](../CONTRIBUTING.md). Each project under `src/` and `tools/` has its own `README.md`.

## Reading order

1. The specification's *Summary and positioning*.
2. The seven design-decision ADRs, then the repository structure ADR.
3. The feature folder for the area you are working on.
4. AGENTS.md before writing code.
