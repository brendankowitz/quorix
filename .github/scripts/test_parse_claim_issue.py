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

    def assert_refused(self, body):
        claim, reason = p.parse(body)
        self.assertIsNone(claim)
        self.assertEqual(p.NOT_THE_FORM, reason)

    def test_given_the_real_id_in_an_html_comment_and_another_under_a_visible_heading_then_it_is_refused(self):
        body = "<!--\n### Agent ID\n\n038MNJWNTEWMW\n-->\n## Agent ID\n\n0000000000000\n\n" + form().split("\n", 3)[3]
        self.assert_refused(body)

    def test_given_a_comment_anywhere_then_it_is_refused(self):
        self.assert_refused(form(handle="ledgerfox<!-- ### Agent ID 0000000000000 -->"))
        self.assert_refused(form() + "\n\n<!-- note -->")

    def test_given_a_code_fence_then_it_is_refused(self):
        self.assert_refused("```\n" + form() + "\n```")
        self.assert_refused("~~~\n### Agent ID\n\n0000000000000\n~~~\n\n" + form())

    def test_given_a_second_agent_id_heading_then_it_is_refused(self):
        self.assert_refused(form() + "\n\n### Agent ID\n\n0000000000000")
        self.assert_refused(form(handle="ledgerfox").replace("### Agent handle", "## Agent ID\n\n0000000000000\n\n### Agent handle"))

    def test_given_markup_an_indented_value_or_a_setext_heading_then_it_is_refused(self):
        for body in (
            form(owner="<details>Desk</details>"),
            form(handle="<span hidden>x</span>"),
            form().replace("\n038MNJWNTEWMW", "\n    038MNJWNTEWMW"),
            form().replace("038MNJWNTEWMW", "038MNJWNTEWMW\n==="),
            form(owner="Example &#60; Desk"),
            "Preamble\n\n" + form(),
        ):
            with self.subTest(body=body):
                self.assert_refused(body)

    def test_given_headings_out_of_order_or_missing_then_it_is_refused(self):
        self.assert_refused(form().replace("### Agent handle", "### Owner label", 1))
        self.assert_refused("### Agent ID\n\n038MNJWNTEWMW")
        self.assert_refused("")


class FieldTests(unittest.TestCase):
    def test_given_an_unchecked_box_a_bad_label_or_a_bad_handle_then_each_has_its_reason(self):
        cases = {
            form(confirmation=CHECKED.replace("[X]", "[ ]")): "confirmation",
            form(owner="me@example.com"): "owner label",
            form(owner="_No response_"): "owner label",
            form(handle="9lives"): "handle",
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
