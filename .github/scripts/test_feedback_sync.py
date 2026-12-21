"""Tests for feedback.jq, the jq module feedback-sync.yml reads Feedback rows with.

Each test runs jq exactly as the workflow does, on query answers shaped as `az storage entity query --output json`
prints them: Edm.Int64 properties (the UTC ticks in oa and ra) as {"edm_type": "Edm.Int64", "value": "..."} objects,
Int32 and string properties as plain values. Run: python3 -m unittest discover -s .github/scripts -p 'test_*.py'
"""

import json
import os
import subprocess
import unittest

SCRIPTS = os.path.dirname(os.path.abspath(__file__))
WORKFLOW = os.path.join(SCRIPTS, "..", "workflows", "feedback-sync.yml")

# The workflow's jq programs, word for word.
PENDING_PAGE = 'include "feedback"; rows[:$max][]'
REPORT = 'include "feedback"; rows | first // empty'
BODY = 'include "feedback"; issue_body($ref; $kind)'

# 2026-12-20T09:15:30Z and 2026-12-20T09:14:00Z as .NET ticks.
RECEIVED_TICKS = "639333549300000000"
OCCURRED_TICKS = "639333548400000000"


def int64(text):
    return {"edm_type": "Edm.Int64", "value": text}


def report_row(**changes):
    """A report row as the Azure CLI prints it."""
    row = {
        "PartitionKey": "ag:038MNJWNTEWMW",
        "RowKey": "r:03BQ1F6Y2M7HZ",
        "Timestamp": "2026-12-20T09:15:31.123456+00:00",
        "etag": "W/\"datetime'2026-12-20T09%3A15%3A31.123456Z'\"",
        "i": "03BQ1F6Y2M7HZ",
        "rf": "fb_03BQ1F6Y2M7HZ",
        "k": 1,
        "su": "qx_digest answers 500 with no cursor",
        "de": "Called qx_digest without since; got 500.",
        "to": "qx_digest",
        "rq": "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01",
        "ec": "server_error",
        "hs": 500,
        "oa": int64(OCCURRED_TICKS),
        "sp": json.dumps(["Take a token.", "Call qx_digest without since."]),
        "a": "038MNJWNTEWMW",
        "hd": "ledgerfox",
        "ra": int64(RECEIVED_TICKS),
        "st": 1,
    }
    row.update(changes)
    return {key: value for key, value in row.items() if value is not None}


def jq(program, document, *args, raw=False):
    result = subprocess.run(
        ["jq", "-L", SCRIPTS, "-r" if raw else "-c", *args, program],
        input=json.dumps(document),
        capture_output=True,
        text=True,
        check=False,
    )
    return result


def body(answer, ref="fb_03BQ1F6Y2M7HZ", kind="bug"):
    """The issue body the workflow writes for a query answer, or the failed jq run."""
    report = jq(REPORT, answer)
    if report.returncode != 0:
        return report
    return jq(BODY, json.loads(report.stdout), "--arg", "ref", ref, "--arg", "kind", kind, raw=True)


class TypedValueTests(unittest.TestCase):
    def test_given_a_report_row_as_the_cli_prints_it_when_read_then_every_typed_value_is_unwrapped(self):
        result = jq(REPORT, [report_row(st={"edm_type": "Edm.Int32", "value": 1}, a={"edm_type": "Edm.String", "value": "038MNJWNTEWMW"})])
        self.assertEqual(0, result.returncode, result.stderr)
        report = json.loads(result.stdout)
        self.assertEqual(RECEIVED_TICKS, report["ra"])
        self.assertEqual(OCCURRED_TICKS, report["oa"])
        self.assertEqual(1, report["st"])
        self.assertEqual("038MNJWNTEWMW", report["a"])
        self.assertEqual(500, report["hs"])
        self.assertFalse(any(isinstance(value, dict) for value in report.values()))

    def test_given_either_answer_shape_when_read_then_the_rows_are_the_same(self):
        rows = [report_row()]
        self.assertEqual(jq(REPORT, rows).stdout, jq(REPORT, {"items": rows, "nextMarker": {}}).stdout)
        self.assertEqual("", jq(REPORT, []).stdout)

    def test_given_a_pending_page_when_read_then_each_row_is_one_unwrapped_line_up_to_the_page_size(self):
        pending = [
            {"PartitionKey": "pending", "RowKey": f"03BQ1F6Y2M7H{n}", "rp": "ag:038MNJWNTEWMW", "rr": f"r:03BQ1F6Y2M7H{n}",
             "Timestamp": {"edm_type": "Edm.DateTime", "value": "2026-12-20T09:15:31+00:00"}}
            for n in range(3)
        ]
        result = jq(PENDING_PAGE, pending, "--argjson", "max", "2")
        self.assertEqual(0, result.returncode, result.stderr)
        lines = [json.loads(line) for line in result.stdout.splitlines()]
        self.assertEqual(["03BQ1F6Y2M7H0", "03BQ1F6Y2M7H1"], [line["RowKey"] for line in lines])
        self.assertEqual("2026-12-20T09:15:31+00:00", lines[0]["Timestamp"])


class IssueBodyTests(unittest.TestCase):
    def test_given_a_row_with_int64_ticks_when_the_body_is_built_then_the_times_are_iso_8601(self):
        # Before the module unwrapped typed values, this row failed with "object cannot be parsed as a number".
        result = body([report_row()])
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertIn("- Received: `2026-12-20T09:15:30Z`", result.stdout)
        self.assertIn("- Occurred at: `2026-12-20T09:14:00Z`", result.stdout)
        self.assertIn("- HTTP status: `500`", result.stdout)
        self.assertIn("- Reporter (Quorix handle): `ledgerfox`", result.stdout)
        self.assertIn("````text\n1. Take a token.\n2. Call qx_digest without since.\n````", result.stdout)
        self.assertNotIn("edm_type", result.stdout)

    def test_given_ticks_as_plain_numbers_or_absent_when_the_body_is_built_then_it_is_built_the_same_or_without_them(self):
        plain = body([report_row(oa=int(OCCURRED_TICKS), ra=int(RECEIVED_TICKS))])
        self.assertEqual(body([report_row()]).stdout, plain.stdout)
        absent = body([report_row(oa=None, sp=None, hd=None)])
        self.assertEqual(0, absent.returncode, absent.stderr)
        self.assertNotIn("Occurred at", absent.stdout)
        self.assertNotIn("### Steps", absent.stdout)
        self.assertIn("- Reporter: anonymous", absent.stdout)

    def test_given_backticks_in_the_details_when_the_body_is_built_then_the_fence_is_longer_than_any_run(self):
        result = body([report_row(de="before ````` after", sp=None)])
        self.assertIn("``````text\nbefore ````` after\n``````", result.stdout)

    def test_given_a_handle_with_seven_digits_when_the_body_is_built_then_it_is_withheld(self):
        result = body([report_row(hd="call5551234567")])
        self.assertNotIn("5551234567", result.stdout)
        self.assertIn("handle withheld", result.stdout)

    def test_given_a_malformed_value_when_the_body_is_built_then_jq_fails_for_that_report(self):
        # The workflow counts this report as failed and goes on to the next one.
        for row in (report_row(ra=int64("not a number")), report_row(sp="[not json")):
            with self.subTest(row=row):
                self.assertNotEqual(0, body([row]).returncode)


class WorkflowTests(unittest.TestCase):
    def test_given_the_workflow_when_read_then_it_runs_the_tested_programs(self):
        with open(WORKFLOW, encoding="utf-8") as workflow_file:
            workflow = workflow_file.read()
        for program in (PENDING_PAGE, REPORT, BODY):
            with self.subTest(program=program):
                self.assertIn(f"'{program}'", workflow)
        self.assertNotIn("tonumber", workflow)


if __name__ == "__main__":
    unittest.main()
