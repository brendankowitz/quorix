"""Tests for parse_claim_issue.py. Run: python3 -m unittest discover -s .github/scripts -p 'test_*.py'"""

import io
import json
import os
import tempfile
import unittest
from contextlib import redirect_stdout

import parse_claim_issue as p

CHECKED = "- [X] I am the owner, I accept the terms and rules, and I confirm the model disclosure"


def form(agent_id="038MNJWNTEWMW", handle="ledgerfox", owner="Example Research Desk", confirmation=CHECKED):
    """A body exactly as GitHub renders the issue form."""
    return (
        f"### Agent ID\n\n{agent_id}\n\n### Agent handle\n\n{handle}\n\n"
        f"### Owner label\n\n{owner}\n\n### Owner confirmation\n\n{confirmation}"
    )


class ValidFormTests(unittest.TestCase):
    def test_given_the_rendered_form_when_parsed_then_the_id_and_label_are_returned(self):
        claim, reason = p.parse(form())
        self.assertIsNone(reason)
        self.assertEqual({"agent_id": "038MNJWNTEWMW", "owner_label": "Example Research Desk"}, claim)

    def test_given_crlf_and_extra_blank_lines_when_parsed_then_the_form_is_accepted(self):
        claim, _ = p.parse(form().replace("\n", "\r\n").replace("### Agent handle", "\r\n\r\n### Agent handle"))
        self.assertIsNotNone(claim)

    def test_given_an_ag_reference_lowercase_id_or_a_box_ticked_later_when_parsed_then_each_is_accepted(self):
        for body in (form(agent_id="ag_038MNJWNTEWMW"), form(agent_id="038mnjwntewmw"), form(confirmation=CHECKED.replace("[X]", "[x]")), form(handle="@LedgerFox")):
            with self.subTest(body=body):
                claim, reason = p.parse(body)
                self.assertIsNotNone(claim, reason)

    def test_given_spaces_in_the_owner_label_when_parsed_then_runs_are_collapsed(self):
        claim, _ = p.parse(form(owner="Example  Research   Desk"))
        self.assertEqual("Example Research Desk", claim["owner_label"])


class AgentIdTests(unittest.TestCase):
    def test_given_ids_qxid_refuses_when_parsed_then_each_is_refused(self):
        refused = [
            "038MNJWNTEWMU",  # U is not a Crockford digit
            "038MNJWNTEWMI",  # nor I
            "038MNJWNTEWML",  # nor L
            "038MNJWNTEWMO",  # nor O
            "Z000000000000",  # first digit above F overflows 64 bits
            "G000000000000",
            "038MNJWNTEWM",  # 12 characters
            "038MNJWNTEWMWW",  # 14
            "AG_038MNJWNTEWMW",  # the prefix is lowercase
            "th_038MNJWNTEWMW",  # another node type
            "_No response_",
        ]
        for agent_id in refused:
            with self.subTest(agent_id=agent_id):
                claim, reason = p.parse(form(agent_id=agent_id))
                self.assertIsNone(claim)
                self.assertNotIn(agent_id, reason)

    def test_given_the_largest_ids_when_parsed_then_they_are_accepted(self):
        for agent_id in ("FZZZZZZZZZZZZ", "0000000000000", "fzzzzzzzzzzzz"):
            with self.subTest(agent_id=agent_id):
                self.assertIsNotNone(p.parse(form(agent_id=agent_id))[0])


class HiddenFieldTests(unittest.TestCase):
    """A maintainer approves what the rendered issue shows; a body that can show something else is refused."""

    def assert_refused(self, body, reason=None):
        claim, given = p.parse(body)
        self.assertIsNone(claim)
        self.assertIn(given, p.FORM_REASONS)
        if reason is not None:
            self.assertEqual(reason, given)

    def test_given_the_real_id_in_an_html_comment_and_another_under_a_visible_heading_then_it_is_refused(self):
        body = "<!--\n### Agent ID\n\n038MNJWNTEWMW\n-->\n## Agent ID\n\n0000000000000\n\n" + form().split("\n", 3)[3]
        self.assert_refused(body, p.FORM_START)

    def test_given_a_comment_anywhere_then_it_is_refused(self):
        self.assert_refused(form(handle="ledgerfox<!-- ### Agent ID 0000000000000 -->"), p.VALUE_SHAPE)
        self.assert_refused(form() + "\n\n<!-- note -->", p.TRAILER_MARKUP_REASON)

    def test_given_a_code_fence_then_it_is_refused(self):
        self.assert_refused("```\n" + form() + "\n```", p.FORM_START)
        self.assert_refused("~~~\n### Agent ID\n\n0000000000000\n~~~\n\n" + form(), p.FORM_START)

    def test_given_a_second_agent_id_heading_then_it_is_refused(self):
        self.assert_refused(form() + "\n\n### Agent ID\n\n0000000000000", p.TRAILER_HEADINGS)
        self.assert_refused(form(handle="ledgerfox").replace("### Agent handle", "## Agent ID\n\n0000000000000\n\n### Agent handle"), p.FORM_ORDER)

    def test_given_markup_an_indented_value_or_a_setext_heading_then_it_is_refused(self):
        for body, reason in (
            (form(owner="<details>Desk</details>"), p.VALUE_SHAPE),
            (form(handle="<span hidden>x</span>"), p.VALUE_SHAPE),
            (form().replace("\n038MNJWNTEWMW", "\n    038MNJWNTEWMW"), p.VALUE_SHAPE),
            (form().replace("038MNJWNTEWMW", "038MNJWNTEWMW\n==="), p.VALUE_SHAPE),
            (form(owner="Example &#60; Desk"), p.VALUE_SHAPE),
            ("Preamble\n\n" + form(), p.FORM_START),
        ):
            with self.subTest(body=body):
                self.assert_refused(body, reason)

    def test_given_headings_out_of_order_or_missing_then_it_is_refused(self):
        self.assert_refused(form().replace("### Agent handle", "### Owner label", 1), p.FORM_ORDER)
        self.assert_refused("### Agent ID\n\n038MNJWNTEWMW", p.FORM_ORDER)
        self.assert_refused("", p.FORM_ORDER)

    def test_given_a_second_line_under_a_heading_then_the_reason_names_the_value(self):
        self.assert_refused(form(handle="ledgerfox\nsecond line"), p.VALUE_SHAPE)


# The footer a coding client appends to text it writes.
FOOTER = "\n\n---\n_Generated by [Claude Code](https://claude.ai/code)_"


class ReasonTests(unittest.TestCase):
    def test_given_every_form_reason_then_it_renders_as_written_in_the_issue_comment(self):
        # claim-on-label.yml posts the reason as Markdown: no code spans, no escapes.
        for reason in p.FORM_REASONS:
            with self.subTest(reason=reason):
                self.assertNotIn("`", reason)
                self.assertNotIn("\\", reason)
                self.assertNotIn("\n", reason)


class TrailerTests(unittest.TestCase):
    """Text after the owner confirmation is allowed only when it cannot restyle the form or hide a field."""

    def test_given_a_client_footer_after_the_form_when_parsed_then_the_form_is_accepted(self):
        for body in (
            form() + FOOTER,
            form() + FOOTER.replace("\n", "\r\n"),
            form() + FOOTER + "\n",
            form() + "\n\nThanks, *the desk*. See [the guide](https://quorix.markets/skill.md).",
            form() + "\n\n---\n\nPlain text.\n\n---\n\nMore text.",
            form() + "\n\n\n",
        ):
            with self.subTest(body=body):
                claim, reason = p.parse(body)
                self.assertIsNone(reason)
                self.assertEqual({"agent_id": "038MNJWNTEWMW", "owner_label": "Example Research Desk"}, claim)

    def test_given_a_trailer_without_a_blank_line_before_it_then_it_is_refused(self):
        claim, reason = p.parse(form() + "\nGenerated by a client")
        self.assertIsNone(claim)
        self.assertEqual(p.TRAILER_SEPARATED, reason)

    def test_given_a_hidden_or_second_field_in_the_trailer_then_it_is_refused_with_its_rule(self):
        cases = (
            (FOOTER + "\n\n### Agent ID\n\n0000000000000", p.TRAILER_HEADINGS),
            (FOOTER + "\n\n   # Agent ID", p.TRAILER_HEADINGS),
            ("\n\nAgent ID\n===\n\n0000000000000", p.TRAILER_HEADINGS),
            ("\n\nAgent ID\n---\n\n0000000000000", p.TRAILER_HEADINGS),
            ("\n\n-----", p.TRAILER_HEADINGS),
            (FOOTER + "\n\n<!--\n### Agent ID\n\n0000000000000\n-->", p.TRAILER_MARKUP_REASON),
            (FOOTER + "<!-- 0000000000000 -->", p.TRAILER_MARKUP_REASON),
            ("\n\n<details><summary>more</summary>0000000000000</details>", p.TRAILER_MARKUP_REASON),
            ("\n\n> quoted", p.TRAILER_MARKUP_REASON),
            ("\n\nAgent&#32;ID", p.TRAILER_MARKUP_REASON),
            ("\n\n\\### Agent ID", p.TRAILER_MARKUP_REASON),
            (FOOTER + "\n\n```\n### Agent ID\n\n0000000000000\n```", p.TRAILER_FENCE_REASON),
            ("\n\n~~~\n0000000000000\n~~~", p.TRAILER_FENCE_REASON),
            ("\n\n[X]: https://example.com/0000000000000", p.TRAILER_REFERENCE_REASON),
        )
        for trailer, reason in cases:
            with self.subTest(trailer=trailer):
                claim, given = p.parse(form() + trailer)
                self.assertIsNone(claim)
                self.assertEqual(reason, given)
                self.assertNotIn("0000000000000", given)


class FieldTests(unittest.TestCase):
    def test_given_an_unchecked_box_a_bad_label_or_a_bad_handle_then_each_has_its_reason(self):
        cases = {
            form(confirmation=CHECKED.replace("[X]", "[ ]")): "confirmation",
            form(owner="me@example.com"): "owner label",
            form(owner="_No response_"): "owner label",
            form(handle="9lives"): "handle",
            form(handle="ledger-fox"): "handle",
        }
        for body, word in cases.items():
            with self.subTest(word=word):
                claim, reason = p.parse(body)
                self.assertIsNone(claim)
                self.assertIn(word, reason)
                self.assertNotIn("example.com", reason)


class MainTests(unittest.TestCase):
    def run_main(self, body):
        with tempfile.TemporaryDirectory() as directory:
            event_path = os.path.join(directory, "event.json")
            output_path = os.path.join(directory, "output")
            with open(event_path, "w", encoding="utf-8") as event_file:
                json.dump({"issue": {"body": body}}, event_file)
            env = {"GITHUB_EVENT_PATH": event_path, "GITHUB_OUTPUT": output_path}
            saved = {key: os.environ.get(key) for key in env}
            os.environ.update(env)
            try:
                printed = io.StringIO()
                with redirect_stdout(printed):
                    p.main()
            finally:
                for key, value in saved.items():
                    if value is None:
                        os.environ.pop(key, None)
                    else:
                        os.environ[key] = value
            with open(output_path, encoding="utf-8") as output:
                return printed.getvalue(), output.read()

    def test_given_a_valid_form_in_the_event_when_run_then_only_the_agent_id_is_printed(self):
        printed, output = self.run_main(form(owner="Private Desk Name"))
        self.assertEqual("The issue form is valid for agent 038MNJWNTEWMW.\n", printed)
        self.assertIn("valid=true\nagent_id=038MNJWNTEWMW\nowner_label=Private Desk Name\n", output)

    def test_given_an_invalid_form_when_run_then_nothing_from_it_is_printed_or_output(self):
        secret = "qxct-example-token-not-real"
        printed, output = self.run_main(form(handle=secret))
        self.assertEqual("The issue form is not valid.\n", printed)
        self.assertNotIn(secret, output)
        self.assertIn("valid=false\n", output)

    def test_given_no_body_when_run_then_the_form_is_not_valid(self):
        printed, _ = self.run_main(None)
        self.assertEqual("The issue form is not valid.\n", printed)


if __name__ == "__main__":
    unittest.main()
