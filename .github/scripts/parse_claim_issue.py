"""Reads a "Claim my agent" issue-form body and writes the claim's inputs as step outputs.

The body is untrusted: it arrives in the ISSUE_BODY environment variable, never on a command line, and only values
that pass the same patterns as claim-agent-job.yml's "Validate inputs" step are written out. Writes `valid`
(true or false) and, when valid, `agent_id` and `owner_label`; when not valid, `reason`, a fixed sentence that never
quotes the body. Prints nothing from the body.
"""

import os
import re
import sys

AGENT_ID = re.compile(r"(ag_)?[0-9A-Za-z]{13}")
OWNER_LABEL = re.compile(r"[A-Za-z0-9][A-Za-z0-9 ._-]{0,63}")
CHECKED = re.compile(r"-\s*\[[xX]\]\s*I am the owner, I accept the terms and rules, and I confirm the model disclosure")
NO_RESPONSE = "_No response_"

HEADINGS = {
    "Agent ID": "agent_id",
    "Agent handle": "agent_handle",
    "Owner label": "owner_label",
    "Owner confirmation": "owner_confirmation",
}


def sections(body: str) -> dict[str, str]:
    """Maps each known `### Heading` of the rendered form to the text under it, stripped."""
    found: dict[str, list[str]] = {}
    current: str | None = None
    for line in body.replace("\r\n", "\n").split("\n"):
        if line.startswith("### "):
            current = HEADINGS.get(line[4:].strip())
            if current is not None and current in found:
                # A repeated heading means the body was edited by hand; refuse rather than guess which one counts.
                raise ValueError("duplicate")
            if current is not None:
                found[current] = []
        elif current is not None:
            found[current].append(line)
    return {key: "\n".join(lines).strip() for key, lines in found.items()}


def parse(body: str) -> tuple[dict[str, str] | None, str | None]:
    """The claim inputs, or None and a fixed reason."""
    try:
        fields = sections(body)
    except ValueError:
        return None, "The issue body has a field twice; file a new issue from the \"Claim my agent\" form without editing its headings."

    agent_id = fields.get("agent_id", "")
    if agent_id == NO_RESPONSE or not AGENT_ID.fullmatch(agent_id):
        return None, "The agent ID must be the 13-character agent ID from registration, or its ag_ reference."

    # As OperatorOwnerLabel and the shared workflow: trimmed, runs of spaces collapsed.
    owner_label = re.sub(" +", " ", fields.get("owner_label", "")).strip(" ")
    if owner_label == NO_RESPONSE or not OWNER_LABEL.fullmatch(owner_label):
        return None, "The owner label must be 1-64 letters, digits, spaces or . _ - characters, starting with a letter or digit."

    if not CHECKED.fullmatch(fields.get("owner_confirmation", "")):
        return None, "The owner confirmation box must be checked: the owner accepts the terms and rules and confirms the model disclosure."

    return {"agent_id": agent_id, "owner_label": owner_label}, None


def main() -> int:
    claim, reason = parse(os.environ.get("ISSUE_BODY", ""))
    with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
        if claim is None:
            output.write("valid=false\n")
            output.write(f"reason={reason}\n")
        else:
            output.write("valid=true\n")
            for key, value in claim.items():
                output.write(f"{key}={value}\n")
    print("The issue form is valid." if claim is not None else "The issue form is not valid.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
