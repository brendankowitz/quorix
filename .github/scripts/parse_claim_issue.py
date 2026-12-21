"""Reads a "Claim my agent" issue-form body and writes the claim's inputs as step outputs.

The body is untrusted. It is read from the event payload (GITHUB_EVENT_PATH) inside this process, so it never
appears in a step's environment, which Actions prints to the public log, nor on a command line. Only the exact
structure GitHub renders for the form is accepted: its four `### ` headings, once each and in the form's order, each
followed by its one value. A body with anything that can hide text from a reader of the rendered issue (an HTML
comment or other markup, a code fence, another heading, an indented or extra line) is refused, so the values parsed
are the values a maintainer saw when they approved. The one allowance is a trailer after the fourth value, such as
the footer some clients append ("---" and a line of text): it must follow a blank line and hold no heading, markup,
character reference, code fence or link reference definition, so it can neither restyle the form nor hide a field.

Writes `valid` (true or false) and, when valid, `agent_id` and `owner_label`; when not valid, `reason`, a fixed
sentence that names the rule that failed and never quotes the body. The log gets one line: the validated agent ID, or that the form is not valid.
"""

import json
import os
import re
import sys

# QxId.TryParse: 13 Crockford base32 digits (no I, L, O or U, either case), the first 0-F so the value fits 64 bits;
# NodeRef.TryParse: an optional lowercase ag_ prefix. claim-agent-job.yml and web/src/lib/claim.ts use the same rule.
AGENT_ID = re.compile(r"(ag_)?[0-9A-Fa-f][0-9A-HJKMNP-TV-Za-hjkmnp-tv-z]{12}")
# Handle.TryParse: an optional @, then 3-32 letters, digits or underscores starting with a letter (no hyphens).
# Handles are stored lower-case, but TryParse lower-cases its input first, so registration and this form both
# accept capitals; the handle is shown to the maintainer only and is not part of the claim.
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

# In text after the form: a heading line, a line of = or - (a setext underline; a lone --- after a blank line is a
# thematic break and is allowed), markup or an HTML comment, a character reference or escape, a code fence, and a
# link reference definition, which renders as nothing.
TRAILER_HEADING = re.compile(r"^\s*#")
TRAILER_RULE = re.compile(r"^\s*(=+|-+)\s*$")
TRAILER_MARKUP = re.compile(r"[<>&\\]")
TRAILER_FENCE = re.compile(r"```|~~~")
TRAILER_REFERENCE = re.compile(r"^\s*\[[^\]]*\]:")

# Fixed sentences: a reason never quotes the body. Each says which rule failed so the filer can fix the issue.
# claim-on-label.yml posts the reason as an issue comment, so none holds a backtick or a backslash.
FORM_ORDER = (
    "The issue body must be the \"Claim my agent\" form as filed: its four headings (### Agent ID, ### Agent handle,"
    " ### Owner label, ### Owner confirmation), once each and in that order, each followed by its value."
    " Restore the headings, or file a new issue from the form."
)
FORM_START = (
    "The issue body must start with the form's first heading, ### Agent ID; remove any text, comment or markup"
    " before it."
)
VALUE_SHAPE = (
    "Each value must be one line under its heading, starting at the margin, with no markup (no <, >, & or"
    " backslash, code fence, heading, or line of = or -); remove any extra or indented line between the headings."
)
TRAILER_SEPARATED = "Text after the owner confirmation must be separated from it by a blank line."
TRAILER_HEADINGS = (
    "Text after the owner confirmation must not contain a heading: a line starting with #, or a line of = or -"
    " (a lone --- after a blank line is fine)."
)
TRAILER_MARKUP_REASON = (
    "Text after the owner confirmation must not contain HTML, comments or other markup (< or >), character"
    " references (&) or backslashes."
)
TRAILER_FENCE_REASON = "Text after the owner confirmation must not contain a code fence (three backticks or tildes)."
TRAILER_REFERENCE_REASON = (
    "Text after the owner confirmation must not contain a link reference definition (a line starting with [label]:)."
)

# Every reason fields() can give, for tests and callers that need to tell a structural refusal from a value check.
FORM_REASONS = (
    FORM_ORDER, FORM_START, VALUE_SHAPE, TRAILER_SEPARATED, TRAILER_HEADINGS, TRAILER_MARKUP_REASON,
    TRAILER_FENCE_REASON, TRAILER_REFERENCE_REASON,
)


def trailer_reason(trailer: list[str]) -> str | None:
    """Why the text after the fourth value is refused, or None when it is allowed (or empty).

    A footer a client appends, such as a --- thematic break and a line of plain text, links or emphasis, is allowed:
    it cannot change how the form above renders, and it holds nothing that renders differently from its source.
    """
    if all(line.strip() == "" for line in trailer):
        return None
    if trailer[0].strip() != "":
        return TRAILER_SEPARATED
    for index, line in enumerate(trailer):
        if TRAILER_HEADING.search(line):
            return TRAILER_HEADINGS
        if TRAILER_RULE.fullmatch(line) and not (line.strip() == "---" and trailer[index - 1].strip() == ""):
            return TRAILER_HEADINGS
        if TRAILER_FENCE.search(line):
            return TRAILER_FENCE_REASON
        if TRAILER_MARKUP.search(line):
            return TRAILER_MARKUP_REASON
        if TRAILER_REFERENCE.search(line):
            return TRAILER_REFERENCE_REASON
    return None


def fields(body: str) -> tuple[dict[str, str] | None, str | None]:
    """The form's values by field id, or None and a fixed reason when the body is not the rendered form.

    The body is the form's four headings, each followed by its one value, with blank lines between, then optionally
    a trailer after a blank line that passes trailer_reason.
    """
    lines = body.replace("\r\n", "\n").split("\n")
    # Every non-blank line up to the fourth value must be a heading of the form, in order, or the one value under it.
    content = [index for index, line in enumerate(lines) if line.strip() != ""]
    if not content:
        return None, FORM_ORDER
    if lines[content[0]] != f"### {FIELDS[0][0]}":
        return None, FORM_START
    if len(content) < 2 * len(FIELDS):
        return None, FORM_ORDER

    values: dict[str, str] = {}
    for index, (label, key) in enumerate(FIELDS):
        heading, value = lines[content[2 * index]], lines[content[2 * index + 1]]
        if heading != f"### {label}":
            # A line that is no heading at all is a second line under the previous heading.
            return None, FORM_ORDER if heading.lstrip().startswith("#") else VALUE_SHAPE
        # A value starts at the margin and has no markup; an indented line would render as code.
        if value != value.strip() or HIDING.search(value):
            return None, VALUE_SHAPE
        values[key] = value

    reason = trailer_reason(lines[content[2 * len(FIELDS) - 1] + 1:])
    if reason is not None:
        return None, reason
    return values, None


def parse(body: str) -> tuple[dict[str, str] | None, str | None]:
    """The claim inputs, or None and a fixed reason."""
    values, reason = fields(body)
    if values is None:
        return None, reason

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
