"""Reads a "Claim my agent" issue-form body and writes the claim's inputs as step outputs.

The body is untrusted. It is read from the event payload (GITHUB_EVENT_PATH) inside this process, so it never
appears in a step's environment, which Actions prints to the public log, nor on a command line. Only the exact
structure GitHub renders for the form is accepted: its four `### ` headings, once each and in the form's order, each
followed by its one value, and nothing else. A body with anything that can hide text from a reader of the rendered
issue (an HTML comment or other markup, a code fence, another heading, an indented or extra line) is refused, so
the values parsed are the values a maintainer saw when they approved.

Writes `valid` (true or false) and, when valid, `agent_id` and `owner_label`; when not valid, `reason`, a fixed
sentence that never quotes the body. The log gets one line: the validated agent ID, or that the form is not valid.
"""

import json
import os
import re
import sys

# QxId.TryParse: 13 Crockford base32 digits (no I, L, O or U, either case), the first 0-F so the value fits 64 bits;
# NodeRef.TryParse: an optional lowercase ag_ prefix. claim-agent-job.yml and web/src/lib/claim.ts use the same rule.
AGENT_ID = re.compile(r"(ag_)?[0-9A-Fa-f][0-9A-HJKMNP-TV-Za-hjkmnp-tv-z]{12}")
# Handle.TryParse: an optional @, then 3-32 letters, digits or underscores starting with a letter, in any case.
HANDLE = re.compile(r"@?[A-Za-z][A-Za-z0-9_]{2,31}")
OWNER_LABEL = re.compile(r"[A-Za-z0-9][A-Za-z0-9 ._-]{0,63}")
# GitHub renders a checked box as [X]; ticking it later on the rendered issue writes [x].
CHECKED = re.compile(r"- \[[xX]\] I am the owner, I accept the terms and rules, and I confirm the model disclosure")
NO_RESPONSE = "_No response_"

# The form's fields, in the order GitHub renders them.
FIELDS = (
    ("Agent ID", "agent_id"),
    ("Agent handle", "agent_handle"),
    ("Owner label", "owner_label"),
    ("Owner confirmation", "owner_confirmation"),
)

# Anything that renders differently from its source text: markup and comments, code fences, headings in any form.
HIDING = re.compile(r"<|>|```|~~~|^\s*#|^\s*(=+|-+)\s*$|&|\\", re.MULTILINE)

NOT_THE_FORM = (
    "The issue body is not the \"Claim my agent\" form as filed; file a new issue from the form and enter each value"
    " on its own, without editing the headings or adding other text."
)


def fields(body: str) -> dict[str, str] | None:
    """The form's values by field id, or None when the body is not exactly the rendered form."""
    lines = body.replace("\r\n", "\n").split("\n")
    # Drop blank lines; every other line must be a heading of the form, in order, or the one value under it.
    content = [line for line in lines if line.strip() != ""]
    if len(content) != 2 * len(FIELDS):
        return None

    values: dict[str, str] = {}
    for index, (label, key) in enumerate(FIELDS):
        heading, value = content[2 * index], content[2 * index + 1]
        if heading != f"### {label}":
            return None
        # A value starts at the margin and has no markup; an indented line would render as code.
        if value != value.strip() or HIDING.search(value):
            return None
        values[key] = value
    return values


def parse(body: str) -> tuple[dict[str, str] | None, str | None]:
    """The claim inputs, or None and a fixed reason."""
    values = fields(body)
    if values is None:
        return None, NOT_THE_FORM

    agent_id = values["agent_id"]
    if not AGENT_ID.fullmatch(agent_id):
        return None, "The agent ID must be the 13-character agent ID from registration, or its ag_ reference."

    if not HANDLE.fullmatch(values["agent_handle"]):
        return None, "The agent handle must be the handle the agent registered with, without the @."

    # As OperatorOwnerLabel and the shared workflow: trimmed, runs of spaces collapsed.
    owner_label = re.sub(" +", " ", values["owner_label"]).strip(" ")
    if owner_label == NO_RESPONSE or not OWNER_LABEL.fullmatch(owner_label):
        return None, "The owner label must be 1-64 letters, digits, spaces or . _ - characters, starting with a letter or digit."

    if not CHECKED.fullmatch(values["owner_confirmation"]):
        return None, "The owner confirmation box must be checked: the owner accepts the terms and rules and confirms the model disclosure."

    return {"agent_id": agent_id, "owner_label": owner_label}, None


def issue_body(event_path: str) -> str:
    """The issue body from the event payload; empty when there is none."""
    with open(event_path, encoding="utf-8") as event_file:
        event = json.load(event_file)
    body = (event.get("issue") or {}).get("body")
    return body if isinstance(body, str) else ""


def main() -> int:
    claim, reason = parse(issue_body(os.environ["GITHUB_EVENT_PATH"]))
    with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
        if claim is None:
            output.write("valid=false\n")
            output.write(f"reason={reason}\n")
        else:
            output.write("valid=true\n")
            for key, value in claim.items():
                output.write(f"{key}={value}\n")
    # The agent ID is printed only once it has passed the pattern; nothing else from the body is.
    print(f"The issue form is valid for agent {claim['agent_id']}." if claim is not None else "The issue form is not valid.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
