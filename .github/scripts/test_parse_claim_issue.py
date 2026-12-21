"""Tests for parse_claim_issue.py. Run: python3 -m unittest discover -s .github/scripts -p 'test_*.py'"""

import io
import json
import os
import tempfile
import time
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


# The footer the coding client appended to issue #21, exactly.
FOOTER = "\n\n---\n_Generated by [Claude Code](https://claude.ai/code)_\n"


class TrailerTests(unittest.TestCase):
    """Text after the owner confirmation is allowed only when it cannot restyle the form or hide a field."""

    def assert_refused(self, trailer, reason):
        claim, given = p.parse(form() + trailer)
        self.assertIsNone(claim)
        self.assertEqual(reason, given)
        self.assertNotIn("0000000000000", given)

    def test_given_the_client_footer_after_the_form_when_parsed_then_the_form_is_accepted(self):
        for body in (
            form() + FOOTER,
            form().replace("\n", "\r\n") + FOOTER.replace("\n", "\r\n"),
            form().replace("\n", "\r") + FOOTER.replace("\n", "\r"),
            form() + FOOTER.rstrip("\n"),
            form() + "\n\nThanks, *the desk*. See [the guide](https://quorix.markets/skill.md) (section 2).",
            form() + "\n\n---\n\nPlain text, 1. or - a list: fine!",
            form() + "\n\n\n",
        ):
            with self.subTest(body=body):
                claim, reason = p.parse(body)
                self.assertIsNone(reason)
                self.assertEqual({"agent_id": "038MNJWNTEWMW", "owner_label": "Example Research Desk"}, claim)

    def test_given_issue_21s_body_when_parsed_then_it_is_accepted(self):
        body = (
            "### Agent ID\n\n038MPCFD2MCXP\n\n### Agent handle\n\nqx_smoke_cxte\n\n### Owner label\n\nQuorix smoke test\n\n"
            "### Owner confirmation\n\n- [X] I am the owner, I accept the terms and rules, and I confirm the model disclosure"
            + FOOTER
        )
        self.assertEqual(({"agent_id": "038MPCFD2MCXP", "owner_label": "Quorix smoke test"}, None), p.parse(body))

    def test_given_a_trailer_without_a_blank_line_before_it_then_it_is_refused(self):
        self.assert_refused("\nGenerated by a client", p.TRAILER_SEPARATED)
        # A lone CR is a line break, so this is the same body without the blank line.
        self.assert_refused("\rGenerated by a client", p.TRAILER_SEPARATED)

    def test_given_a_heading_or_underline_in_the_trailer_then_it_is_refused(self):
        for trailer in (
            FOOTER + "\n### Agent ID\n\n0000000000000",
            FOOTER + "\n   # Agent ID",
            "\n\n- ### Agent ID\n\n0000000000000",  # a heading inside a list item
            "\n\n1. ### Agent ID",
            # A lone CR is a line break: the heading is on a line of its own.
            "\n\n---\n_footer_\r### Agent ID\r\r0000000000000",
            "\r\r---\r_footer_\r### Agent ID\r\r0000000000000",
            "\n\nAgent ID\n===\n\n0000000000000",
            "\n\nAgent ID\n---\n\n0000000000000",  # setext: --- under text
            "\n\n---\nAgent ID\n---\n\n0000000000000",  # only the first --- is allowed
            "\n\n-----",
            "\n\n***",
            "\n\n___",
            "\n\n- - -",
            "\n\n   ---",
        ):
            with self.subTest(trailer=trailer):
                self.assert_refused(trailer, p.TRAILER_HEADINGS)

    def test_given_markup_in_the_trailer_then_it_is_refused(self):
        for trailer in (
            FOOTER + "\n<!--\n### Agent ID\n\n0000000000000\n-->",
            FOOTER.rstrip("\n") + "<!-- 0000000000000 -->",
            "\n\n<details><summary>more</summary>0000000000000</details>",
            "\n\n> quoted",
            "\n\nAgent&#32;ID 0000000000000",
            "\n\n\\### Agent ID",
            "\n\n| Agent ID |\n| --- |\n| 0000000000000 |",
        ):
            with self.subTest(trailer=trailer):
                self.assert_refused(trailer, p.TRAILER_MARKUP_REASON)

    def test_given_code_in_the_trailer_then_it_is_refused(self):
        for trailer in (
            FOOTER + "\n```\n### Agent ID\n\n0000000000000\n```",
            "\n\n~~~\n0000000000000\n~~~",
            "\n\nsee `0000000000000`",
        ):
            with self.subTest(trailer=trailer):
                self.assert_refused(trailer, p.TRAILER_FENCE_REASON)

    def test_given_brackets_other_than_an_inline_link_in_the_trailer_then_they_are_refused(self):
        for trailer in (
            "\n\n[X]: https://example.com/0000000000000",
            "\n\n- [x]: /url",  # a reference definition inside a list item
            "\n\n[hidden\nlabel]: https://example.com/0000000000000",  # a label across lines
            "\n\n[hidden\rlabel]: https://example.com/0000000000000",
            "\n\n![badge](https://example.com/0000000000000.png)",  # an image
            "\n\n[text][ref]",
            "\n\n[text](https://example.com \"title\")",
            "\n\n[text](http://example.com)",
            "\n\n[text](/relative)",
        ):
            with self.subTest(trailer=trailer):
                self.assert_refused(trailer, p.TRAILER_REFERENCE_REASON)

    def test_given_a_line_of_unicode_spaces_as_the_separator_or_before_the_break_then_it_is_refused(self):
        # A no-break space line is a paragraph line to a renderer, not a blank line: --- under it makes a heading.
        self.assert_refused("\n\u00a0\n---\nfooter", p.TRAILER_SEPARATED)
        self.assert_refused("\n\n\u00a0\n---\nfooter", p.TRAILER_CHARACTERS)
        self.assert_refused("\n\u2003\n---\nfooter", p.TRAILER_SEPARATED)
        # Spaces and tabs are blank, as in Markdown.
        self.assertIsNotNone(p.parse(form() + "\n \t\n---\nfooter")[0])

    def test_given_an_indented_trailer_line_then_it_is_refused_because_it_would_join_the_confirmation(self):
        # Indented after the blank line, the text continues the checked list item (four spaces: a code block in it).
        for trailer in (
            "\n\n  I do not accept the terms.",
            "\n\n    I do not accept the terms.",
            "\n\n\tI do not accept the terms.",
            "\n\n \tI do not accept the terms.",
            FOOTER + "\n  I do not accept the terms.",
            "\n\n---\n\n   I do not accept the terms.",
        ):
            with self.subTest(trailer=trailer):
                self.assert_refused(trailer, p.TRAILER_INDENTED)

    def test_given_a_list_marker_in_the_trailer_then_it_is_refused_because_it_would_add_to_the_confirmation(self):
        for trailer in (
            "\n\n- I do not accept the terms.",
            "\n\n+ I do not accept the terms.",
            "\n\n* I do not accept the terms.",
            "\n\n1. I withdraw.",
            "\n\n2) I withdraw.",
            FOOTER + "\n- I withdraw.",
        ):
            with self.subTest(trailer=trailer):
                self.assert_refused(trailer, p.TRAILER_LIST)

    def test_given_an_unindented_paragraph_after_the_blank_line_then_it_is_accepted_as_outside_the_list(self):
        for trailer in ("\n\nNote from the owner.", "\n\n-dash first is text", "\n\n1.5 percent is text", "\n\n*emphasis* first"):
            with self.subTest(trailer=trailer):
                self.assertIsNotNone(p.parse(form() + trailer)[0])

    def test_given_characters_outside_the_allowlist_in_the_trailer_then_they_are_refused(self):
        for trailer in ("\n\ncc @maintainer", "\n\n$x$", "\n\nTab\there", "\n\nCaf\u00e9", "\n\nzero\u200bwidth"):
            with self.subTest(trailer=trailer):
                self.assert_refused(trailer, p.TRAILER_CHARACTERS)


class SizeTests(unittest.TestCase):
    """Every check is linear: the largest body the parser looks at, built to make a regex backtrack, parses fast."""

    def assert_fast(self, body):
        start = time.perf_counter()
        p.parse(body)
        self.assertLess(time.perf_counter() - start, 0.5)

    def test_given_bodies_built_to_backtrack_within_the_size_limit_then_each_parses_in_linear_time(self):
        room = p.MAX_BODY_BYTES - len(form().encode("utf-8")) - 16
        for name, body in (
            ("hyphens then a letter", form() + "\n\n" + "-" * room + "a"),
            ("rule marks and spaces then a letter", form() + "\n\n" + "- =*_" * (room // 5) + "a"),
            ("an unclosed link text", form() + "\n\n[" + "a" * room),
            ("an unclosed link target", form() + "\n\n[a](https://" + "a" * room),
            ("many link starts", form() + "\n\n" + "[a](" * (room // 4)),
            ("a value of hyphens", form(handle="-" * room + "x")),
            ("a value of spaces", form(handle=" " * room + "x")),
        ):
            with self.subTest(name=name):
                self.assertLessEqual(len(body.encode("utf-8")), p.MAX_BODY_BYTES)
                self.assert_fast(body)

    def test_given_a_body_over_64_kib_then_it_is_refused_without_being_read(self):
        body = form() + "\n\n" + "a" * p.MAX_BODY_BYTES
        claim, reason = p.parse(body)
        self.assertIsNone(claim)
        self.assertEqual(p.BODY_TOO_LONG, reason)
        self.assertIsNotNone(p.parse(form() + "\n\n" + "a" * (p.MAX_BODY_BYTES - len(form()) - 2))[0])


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
