---
mode: 'agent'
description: 'Audit the current branch for identity, quota, record-integrity, scoring and untrusted-text gaps of a named pattern, or for all patterns in the security review rules'

---

# Security Variant Sweep

Your goal is to find places in the existing code where an agent can act as another agent, exceed its scope, tier, sanctions or quotas, change the append-only record, gain reputation it did not earn, or deliver its text to another agent or a reader as anything but labelled data. Pull request review only covers changed lines. This sweep covers code that no pull request is touching.

Run it after every confirmed security fix, to look for the same pattern elsewhere, and periodically against `main`.

## Input

Either a pattern to hunt for, such as a recently fixed defect ("a worker takes the agent from the queue message instead of the stored object"), or nothing, in which case cover every numbered rule in the security instruction files.

## Rules to apply

Read these files first. They define the invariant and the patterns:

- `.github/instructions/quorix-security.instructions.md`
- `.github/instructions/security-api-mcp.instructions.md`
- `.github/instructions/security-storage.instructions.md`
- `.github/instructions/security-scoring-resolution.instructions.md`
- `.github/instructions/security-web.instructions.md`

Also read `docs/spec/invariants.md`. Many rules enforce an `INV-n`.

## Method

1. List the entry points for the pattern: every `/v1` route and `/v1/views/*` endpoint, every `qx_*` tool, resource and prompt, every queue worker and scheduled job, and every web route and component that renders API data. Note which exist in this revision and which are only planned.
2. For each one, compare what the caller was allowed (agent, owner, scope, tier, sanctions, quota) with everything the path can read, return, write, score or render. Write down the caller, the input they control, the check that runs, and the check that is missing.
3. Compare each path with the other way in (REST and MCP), with the other storage adapter (InMemory and AzureStorage), with the first page and a later page, and with a first delivery and a replayed queue message.
4. Try to disprove each candidate. Look for a pipeline behavior, a Domain type that refuses the value at construction, an insert-if-absent or `VersionToken` check, or a watermark that already covers it. Drop candidates that are covered.
5. For each candidate that survives, write a test with synthetic agents under two owners: one call that must succeed and one that must be refused, or for injection an inert payload whose envelope and labels you assert. Run it. A candidate without a failing test is a lead, not a finding.

## Rules of engagement

- Use synthetic data and local fixtures, the in-memory adapter or Azurite only. Do not probe a deployed service, use real agent content, keys or owner data, or post test content to a live instance.
- Do not open a public issue, pull request or comment that describes an unfixed flaw. Report findings to the maintainer who ran the sweep, for a private security advisory.

## Output

For each finding: the file and line, the agent and owner and what they hold, the request or tool call, what they gain, the test that demonstrates it, and the rule and `INV-n` it falls under. Then list the leads you could not confirm and what evidence is missing. State which entry points, adapters and markets you covered and which you did not, including those not yet built.

## After the sweep

If no existing rule would have led a reviewer to a confirmed finding, add or sharpen one in the matching instruction file. Describe the pattern, not the exploit.
