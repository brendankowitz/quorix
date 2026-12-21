"""Tests for feedback-sync.yml's script (feedback_sync.sh) and its jq module (feedback.jq).

The jq tests run the module's programs exactly as the script does, on query answers shaped as `az storage entity
query --output json` prints them: Edm.Int64 properties (the UTC ticks in oa and ra) as {"edm_type": "Edm.Int64",
"value": "..."} objects, Int32 and string properties as plain values. The script tests run feedback_sync.sh with
stand-ins for az and gh on PATH that keep the table and the issues in a JSON file and can fail chosen calls.
Run: python3 -m unittest discover -s .github/scripts -p 'test_*.py'
"""

import json
import os
import shutil
import subprocess
import sys
import tempfile
import textwrap
import unittest

SCRIPTS = os.path.dirname(os.path.abspath(__file__))
WORKFLOW = os.path.join(SCRIPTS, "..", "workflows", "feedback-sync.yml")
SYNC = os.path.join(SCRIPTS, "feedback_sync.sh")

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


class AttemptTests(unittest.TestCase):
    def test_given_fc_in_any_form_when_the_next_attempt_is_counted_then_it_increments_or_reaches_the_limit(self):
        cases = (
            ({}, 1), ({"fc": None}, 1), ({"fc": 1}, 2), ({"fc": "1"}, 2), ({"fc": int64("1")}, 2),
            ({"fc": 2}, 3), ({"fc": "2"}, 3), ({"fc": 7}, 3),
            ({"fc": "two"}, 3), ({"fc": -1}, 3), ({"fc": 1.5}, 3), ({"fc": ""}, 3),
        )
        for row, expected in cases:
            with self.subTest(row=row):
                unwrapped = json.loads(jq('include "feedback"; rows | first', [row]).stdout)
                result = jq('include "feedback"; attempt($max)', unwrapped, "--argjson", "max", "3")
                self.assertEqual(0, result.returncode, result.stderr)
                self.assertEqual(expected, json.loads(result.stdout))


class SelfTestFixtureTests(unittest.TestCase):
    def test_given_the_self_test_fixture_then_it_is_a_row_as_az_prints_it_and_builds_the_expected_issue(self):
        with open(os.path.join(SCRIPTS, "feedback_selftest.json"), encoding="utf-8") as fixture_file:
            fixture = json.load(fixture_file)
        self.assertEqual({"edm_type": "Edm.Int64", "value": RECEIVED_TICKS}, fixture[0]["ra"])
        result = body(fixture, ref="fb_SELFTEST")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertIn("- Received: `2026-12-20T09:15:30Z`", result.stdout)
        self.assertIn("2. Call qx_digest without since.", result.stdout)


class WorkflowTests(unittest.TestCase):
    def test_given_the_workflow_and_its_script_when_read_then_they_run_the_tested_programs(self):
        with open(WORKFLOW, encoding="utf-8") as workflow_file:
            workflow = workflow_file.read()
        with open(SYNC, encoding="utf-8") as script_file:
            script = script_file.read()
        self.assertIn("run: bash .github/scripts/feedback_sync.sh", workflow)
        for program in (PENDING_PAGE, REPORT, BODY):
            with self.subTest(program=program):
                self.assertIn(f"'{program}'", script)
        self.assertNotIn("tonumber", workflow + script)


# Stand-ins for the Azure CLI and the GitHub CLI. State: {"pending": [rows], "reports": {"pk|rk": row}, "issues":
# [{number, url, title}], "quarantine": {RowKey: row}, "fail": {"query", "merge" or "insert": {"pk|rk": spec}, "create": {"fb_...": spec}}}, where a spec
# is an exit code or [exit code, error text].
FAKE_AZ = textwrap.dedent("""\
    import json, os, re, sys
    path = os.environ["FAKE_STATE"]
    state = json.load(open(path))
    args = sys.argv[1:]
    def opt(name):
        return args[args.index(name) + 1]
    def save():
        json.dump(state, open(path, "w"))
    def fail(spec):
        code, message = spec if isinstance(spec, list) else (spec, "failed")
        print(message, file=sys.stderr)
        sys.exit(code)
    if args[:3] == ["storage", "account", "list"]:
        print("qxstorage")
    elif args[:3] == ["storage", "entity", "query"]:
        query = opt("--filter")
        page = re.fullmatch(r"PartitionKey eq 'pending'(?: and RowKey gt '([^']*)')?", query)
        point = re.fullmatch(r"PartitionKey eq '([^']*)' and RowKey eq '([^']*)'", query)
        if page:
            rows = sorted((r for r in state["pending"] if r["RowKey"] > (page.group(1) or "")), key=lambda r: r["RowKey"])
            print(json.dumps({"items": rows[: int(opt("--num-results"))]}))
        else:
            key = point.group(1) + "|" + point.group(2)
            if key in state["fail"].get("query", {}):
                fail(state["fail"]["query"][key])
            row = state["reports"].get(key)
            print(json.dumps([row] if row else []))
    elif args[:3] in (["storage", "entity", "merge"], ["storage", "entity", "insert"]):
        given = dict(a.split("=", 1) for a in args[args.index("--entity") + 1:] if "=" in a and not a.startswith("--"))
        values = {k: (int(v) if given.get(k + "@odata.type") == "Edm.Int32" else v) for k, v in given.items() if "@" not in k}
        key = values["PartitionKey"] + "|" + values["RowKey"]
        if key in state["fail"].get(args[2], {}):
            fail(state["fail"][args[2]][key])
        if args[2] == "insert":
            assert values["PartitionKey"] == "quarantine" and opt("--if-exists") == "replace"
            state["quarantine"][values["RowKey"]] = values
        elif values["PartitionKey"] == "pending":
            next(r for r in state["pending"] if r["RowKey"] == values["RowKey"]).update(values)
        else:
            state["reports"][key].update(values)
        save()
    elif args[:3] == ["storage", "entity", "delete"]:
        state["pending"] = [r for r in state["pending"] if r["RowKey"] != opt("--row-key")]
        save()
    else:
        sys.exit("unexpected az call: " + " ".join(args))
    """)

FAKE_GH = textwrap.dedent("""\
    import json, os, re, sys
    path = os.environ["FAKE_STATE"]
    state = json.load(open(path))
    args = sys.argv[1:]
    if args[:2] == ["issue", "list"]:
        ref = re.search(r'"(fb_[^"]+)"', args[args.index("--search") + 1]).group(1)
        print(json.dumps([i for i in state["issues"] if ref in i["title"]]))
    elif args[:2] == ["issue", "create"]:
        title = args[args.index("--title") + 1]
        for ref, spec in state["fail"].get("create", {}).items():
            if ref in title:
                code, message = spec if isinstance(spec, list) else (spec, "create failed")
                print(message, file=sys.stderr)
                sys.exit(code)
        number = len(state["issues"]) + 1
        url = "https://github.com/" + os.environ["GH_REPO"] + "/issues/" + str(number)
        state["issues"].append({"number": number, "url": url, "title": title})
        json.dump(state, open(path, "w"))
        print(url)
    else:
        sys.exit("unexpected gh call: " + " ".join(args))
    """)


def report_id(n):
    """The n-th of a run of time-ordered report IDs (13 Crockford base32 digits)."""
    return "03BQ1F6Y2M7H" + "0123456789ABCDEFGHJKMNPQRSTVWXYZ"[n]


def pending_row(n, timestamp="2026-12-20T09:15:31+00:00", **changes):
    row = {"PartitionKey": "pending", "RowKey": report_id(n), "rp": "ag:038MNJWNTEWMW", "rr": f"r:{report_id(n)}",
           "Timestamp": {"edm_type": "Edm.DateTime", "value": timestamp}}
    row.update(changes)
    return row


def stored_report(n, **changes):
    return report_row(RowKey=f"r:{report_id(n)}", i=report_id(n), su=f"report {n}", **changes)


class SyncScriptTests(unittest.TestCase):
    """feedback_sync.sh end to end, against the stand-ins."""

    def setUp(self):
        self.directory = tempfile.TemporaryDirectory()
        self.addCleanup(self.directory.cleanup)
        root = self.directory.name
        bin_dir = os.path.join(root, "bin")
        os.mkdir(bin_dir)
        for name, source in (("az", FAKE_AZ), ("gh", FAKE_GH)):
            with open(os.path.join(root, name + ".py"), "w", encoding="utf-8") as fake:
                fake.write(source)
            launcher = os.path.join(bin_dir, name)
            with open(launcher, "w", encoding="utf-8") as script:
                script.write(f'#!/bin/sh\nexec "{sys.executable}" -I "{os.path.join(root, name + ".py")}" "$@"\n')
            os.chmod(launcher, 0o755)
        self.state_path = os.path.join(root, "state.json")
        self.env = {
            "PATH": bin_dir + os.pathsep + os.environ["PATH"],
            "FAKE_STATE": self.state_path,
            "RESOURCE_GROUP": "quorix",
            "TABLE": "Feedback",
            "MAX_REPORTS": "20",
            "PAGE_SIZE": "50",
            "MAX_EXAMINED": "1000",
            "GH_REPO": "example/quorix",
            "RUNNER_TEMP": os.path.join(root, "runner"),
        }

    def given(self, numbers, fail=None, **reports):
        state = {"pending": [pending_row(n) for n in numbers],
                 "reports": {f"ag:038MNJWNTEWMW|r:{report_id(n)}": reports.get(f"r{n}", stored_report(n)) for n in numbers},
                 "issues": [], "quarantine": {}, "fail": fail or {}}
        self.write(state)

    def write(self, state):
        with open(self.state_path, "w", encoding="utf-8") as state_file:
            json.dump(state, state_file)

    def state(self):
        with open(self.state_path, encoding="utf-8") as state_file:
            return json.load(state_file)

    def sync(self, max_reports="20", script=SYNC):
        env = dict(self.env, MAX_REPORTS=max_reports)
        return subprocess.run(["bash", script], env=env, capture_output=True, text=True, check=False)

    def broken_copy(self, old, new):
        """A copy of the scripts whose feedback.jq has old replaced by new; returns the copied feedback_sync.sh."""
        copy = os.path.join(self.directory.name, "scripts")
        os.mkdir(copy)
        for name in ("feedback_sync.sh", "feedback_selftest.json", "feedback.jq"):
            shutil.copy(os.path.join(SCRIPTS, name), copy)
        module = os.path.join(copy, "feedback.jq")
        with open(module, encoding="utf-8") as module_file:
            text = module_file.read()
        self.assertIn(old, text)
        with open(module, "w", encoding="utf-8") as module_file:
            module_file.write(text.replace(old, new))
        return os.path.join(copy, "feedback_sync.sh")

    def test_given_pending_reports_as_the_cli_prints_them_when_synced_then_each_is_published_once(self):
        self.given([0, 1])
        first = self.sync()
        second = self.sync()
        self.assertEqual(0, first.returncode, first.stdout + first.stderr)
        self.assertIn("created 2 issue(s); completed 2 report(s); skipped 0; 0 failed", first.stdout)
        state = self.state()
        self.assertEqual(["Bug: report 0 [fb_03BQ1F6Y2M7H0]", "Bug: report 1 [fb_03BQ1F6Y2M7H1]"], [i["title"] for i in state["issues"]])
        self.assertEqual([], state["pending"])
        self.assertEqual({2}, {r["st"] for r in state["reports"].values()})
        self.assertIn("Examined 0 pending row(s); created 0 issue(s)", second.stdout)

    def test_given_an_issue_created_whose_row_update_fails_then_it_counts_toward_the_cap_and_the_failure_is_reported(self):
        self.given([0, 1], fail={"merge": {f"ag:038MNJWNTEWMW|r:{report_id(0)}": 1}})
        result = self.sync(max_reports="1")
        self.assertEqual(1, result.returncode)
        self.assertIn("fb_03BQ1F6Y2M7H0: its issue was created but the report was not marked published", result.stdout)
        self.assertIn("created 1 issue(s); completed 0 report(s); skipped 0; 1 failed", result.stdout)
        state = self.state()
        self.assertEqual(1, len(state["issues"]), "the cap counts the created issue although its row was not updated")
        self.assertEqual(2, len(state["pending"]))

        # The next run reuses that issue (it creates none for it) and creates the next report's.
        state["fail"] = {}
        self.write(state)
        retry = self.sync(max_reports="1")
        self.assertEqual(0, retry.returncode, retry.stdout + retry.stderr)
        self.assertIn("fb_03BQ1F6Y2M7H0: issue #1 already exists.", retry.stdout)
        self.assertIn("created 1 issue(s); completed 2 report(s)", retry.stdout)
        self.assertEqual(2, len(self.state()["issues"]))

    def test_given_a_command_that_fails_with_the_old_skip_code_then_the_report_is_a_failure_not_a_skip(self):
        self.given([0, 1], fail={"create": {"fb_03BQ1F6Y2M7H0": 3}})
        result = self.sync()
        self.assertEqual(1, result.returncode)
        self.assertIn("fb_03BQ1F6Y2M7H0: not published (exit 3)", result.stdout)
        self.assertIn("created 1 issue(s); completed 1 report(s); skipped 0; 1 failed", result.stdout)
        self.assertEqual([report_id(0)], [r["RowKey"] for r in self.state()["pending"]])

    def test_given_an_orphan_and_an_already_published_report_when_synced_then_both_are_skipped_and_cleared(self):
        self.given([0, 1], r1=stored_report(1, st=2))
        state = self.state()
        state["pending"][0] = pending_row(0, timestamp="2026-01-01T00:00:00+00:00")
        del state["reports"][f"ag:038MNJWNTEWMW|r:{report_id(0)}"]
        self.write(state)
        result = self.sync()
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        self.assertIn("created 0 issue(s); completed 0 report(s); skipped 2; 0 failed", result.stdout)
        self.assertEqual([], self.state()["pending"])
        self.assertEqual([], self.state()["issues"])

    def test_given_a_malformed_row_when_synced_then_it_fails_alone_without_its_text_in_the_log(self):
        # jq's own error would quote the value: report text must never reach the public log.
        for change in ({"ra": int64("secret 5551234567")}, {"sp": "[secret 5551234567"}):
            with self.subTest(change=change):
                self.given([0, 1], r0=stored_report(0, **change))
                result = self.sync()
                self.assertEqual(1, result.returncode)
                self.assertIn("fb_03BQ1F6Y2M7H0: the issue body could not be built", result.stdout)
                self.assertIn("created 1 issue(s); completed 1 report(s); skipped 0; 1 failed", result.stdout)
                self.assertNotIn("5551234567", result.stdout + result.stderr)


    def test_given_an_outage_error_from_gh_or_az_then_the_run_stops_at_once(self):
        cases = (
            {"create": {"fb_03BQ1F6Y2M7H0": [1, "HTTP 503: Service Unavailable (https://api.github.com/graphql)"]}},
            {"create": {"fb_03BQ1F6Y2M7H0": [1, "API rate limit exceeded for installation. HTTP 403"]}},
            {"query": {f"ag:038MNJWNTEWMW|r:{report_id(0)}": [1, "ERROR: AuthenticationFailed: Server failed to authenticate the request."]}},
            {"query": {f"ag:038MNJWNTEWMW|r:{report_id(0)}": [1, "ERROR: <urllib3.connection.HTTPSConnection>: Failed to establish a new connection: Max retries exceeded"]}},
        )
        for fail in cases:
            with self.subTest(fail=fail):
                self.given([0, 1, 2], fail=fail)
                result = self.sync()
                self.assertEqual(1, result.returncode)
                self.assertIn("Stopping the run: an az or gh call failed with a sign-in, permission, rate-limit, network or server error", result.stdout)
                self.assertIn("Examined 1 pending row(s); created 0 issue(s); completed 0 report(s); skipped 0; 1 failed", result.stdout)
                self.assertEqual([1, None, None], [r.get("fc") for r in self.state()["pending"]])
                self.assertEqual([], self.state()["issues"])

    def test_given_consecutive_call_failures_then_the_run_stops_at_the_limit_and_records_an_attempt_on_each(self):
        fail = {"create": {f"fb_{report_id(n)}": [1, "HTTP 422: Validation Failed"] for n in range(5)}}
        self.given(range(5), fail=fail)
        result = self.sync()
        self.assertEqual(1, result.returncode)
        self.assertIn("Stopping the run: 3 failures in a row", result.stdout)
        self.assertIn("Examined 3 pending row(s); created 0 issue(s); completed 0 report(s); skipped 0; 3 failed; 0 quarantined", result.stdout)
        self.assertEqual([1, 1, 1, None, None], [r.get("fc") for r in self.state()["pending"]])

    def test_given_three_invalid_rows_then_a_good_one_then_the_good_one_is_published_and_still_is_on_a_rerun(self):
        bad = {f"r{n}": stored_report(n, ra=int64("bad")) for n in range(3)}
        self.given(range(4), **bad)
        first = self.sync()
        self.assertEqual(1, first.returncode)
        self.assertNotIn("Stopping the run", first.stdout)
        self.assertIn("Examined 4 pending row(s); created 1 issue(s); completed 1 report(s); skipped 0; 3 failed; 3 quarantined", first.stdout)
        state = self.state()
        self.assertEqual(["Bug: report 3 [fb_03BQ1F6Y2M7H3]"], [i["title"] for i in state["issues"]])
        self.assertEqual([], state["pending"])
        self.assertEqual({report_id(n) for n in range(3)}, set(state["quarantine"]))
        # Keys and the attempt count only: nothing of the report is copied.
        self.assertEqual({"PartitionKey", "RowKey", "rp", "rr", "fc"}, set(state["quarantine"][report_id(0)]))
        self.assertNotIn("bad", first.stdout + first.stderr)

        # A newer report arrives; the next run publishes it and does not read the quarantined rows again.
        state["pending"].append(pending_row(4))
        state["reports"][f"ag:038MNJWNTEWMW|r:{report_id(4)}"] = stored_report(4)
        self.write(state)
        second = self.sync()
        self.assertEqual(0, second.returncode, second.stdout + second.stderr)
        self.assertIn("Examined 1 pending row(s); created 1 issue(s); completed 1 report(s); skipped 0; 0 failed; 0 quarantined", second.stdout)

    def test_given_rows_whose_calls_keep_failing_at_the_front_then_they_are_quarantined_after_the_attempt_limit(self):
        # Three rows whose gh call fails every run stop each run before the fourth; after three runs they are
        # quarantined and the fourth is published: no row holds the others back for more than MAX_ROW_ATTEMPTS runs.
        fail = {"create": {f"fb_{report_id(n)}": [1, "HTTP 422: Validation Failed"] for n in range(3)}}
        self.given(range(4), fail=fail)
        outputs = [self.sync().stdout for _ in range(3)]
        self.assertIn("3 failed; 0 quarantined", outputs[0])
        self.assertIn("3 failed; 0 quarantined", outputs[1])
        self.assertIn("created 1 issue(s); completed 1 report(s); skipped 0; 3 failed; 3 quarantined", outputs[2])
        state = self.state()
        self.assertEqual([], state["pending"])
        self.assertEqual({3}, {row["fc"] for row in state["quarantine"].values()})
        self.assertEqual(["Bug: report 3 [fb_03BQ1F6Y2M7H3]"], [i["title"] for i in state["issues"]])

    def test_given_isolated_bad_rows_between_good_ones_then_the_run_goes_through_them_all(self):
        bad = {f"r{n}": stored_report(n, ra=int64("bad")) for n in (0, 2, 4)}
        self.given(range(5), **bad)
        result = self.sync()
        self.assertEqual(1, result.returncode)
        self.assertNotIn("Stopping the run", result.stdout)
        self.assertIn("Examined 5 pending row(s); created 2 issue(s); completed 2 report(s); skipped 0; 3 failed; 3 quarantined", result.stdout)

    def test_given_an_error_that_names_the_row_not_the_platform_then_the_run_goes_on(self):
        self.given([0, 1], fail={"create": {"fb_03BQ1F6Y2M7H0": [1, "HTTP 422: Validation Failed (title is too long)"]}})
        result = self.sync()
        self.assertEqual(1, result.returncode)
        self.assertNotIn("Stopping the run", result.stdout)
        self.assertIn("created 1 issue(s); completed 1 report(s); skipped 0; 1 failed", result.stdout)


    def test_given_a_row_whose_own_failure_reads_like_an_outage_then_it_stops_runs_only_until_the_attempt_limit(self):
        self.given([0, 1], fail={"create": {"fb_03BQ1F6Y2M7H0": [1, "HTTP 403: You have exceeded a secondary rate limit"]}})
        outputs = [self.sync().stdout for _ in range(3)]
        self.assertIn("Stopping the run: an az or gh call failed", outputs[0])
        self.assertIn("Stopping the run: an az or gh call failed", outputs[1])
        # The third run quarantines it and, with the row blamed, goes on to publish the row behind it.
        self.assertIn("fb_03BQ1F6Y2M7H0: moved to the quarantine partition after 3 failed attempt(s)", outputs[2])
        self.assertNotIn("Stopping the run", outputs[2])
        self.assertEqual(["Bug: report 1 [fb_03BQ1F6Y2M7H1]"], [i["title"] for i in self.state()["issues"]])

    def test_given_a_real_outage_when_a_row_reaches_the_attempt_limit_then_the_next_row_stops_the_run(self):
        outage = [1, "HTTP 503: Service Unavailable"]
        self.given([0, 1, 2], fail={"create": {f"fb_{report_id(n)}": outage for n in range(3)}})
        outputs = [self.sync().stdout for _ in range(3)]
        self.assertIn("Examined 2 pending row(s); created 0 issue(s); completed 0 report(s); skipped 0; 2 failed; 1 quarantined", outputs[2])
        self.assertIn("Stopping the run: an az or gh call failed", outputs[2])
        self.assertEqual([report_id(1), report_id(2)], [r["RowKey"] for r in self.state()["pending"]])


    def test_given_a_broken_body_builder_then_the_run_stops_before_reading_any_row_and_quarantines_nothing(self):
        script = self.broken_copy("def ticks: ", 'def ticks: error("broken"); def unused_ticks: ')
        self.given(range(3))
        before = self.state()
        result = self.sync(script=script)
        self.assertEqual(1, result.returncode)
        self.assertIn("::error::The issue title or body builder fails on a known-good row", result.stdout)
        self.assertNotIn("Examined", result.stdout)
        self.assertEqual(before, self.state())

    def test_given_many_invalid_rows_then_each_run_quarantines_at_most_the_limit_and_the_good_row_behind_them_is_published(self):
        bad = {f"r{n}": stored_report(n, ra=int64("bad")) for n in range(10)}
        self.given(range(11), **bad)
        outputs = [self.sync() for _ in range(4)]
        for result in outputs[:3]:
            self.assertEqual(1, result.returncode)
            self.assertIn("3 quarantined.", result.stdout)
            self.assertIn("Stopping the run: the run reached its limit of 3 quarantined rows", result.stdout)
        self.assertIn("created 1 issue(s); completed 1 report(s); skipped 0; 1 failed; 1 quarantined.", outputs[3].stdout)
        state = self.state()
        self.assertEqual(10, len(state["quarantine"]))
        self.assertEqual([], state["pending"])
        self.assertEqual(["Bug: report 10 [fb_03BQ1F6Y2M7HA]"], [i["title"] for i in state["issues"]])

    def test_given_a_quarantine_write_that_fails_with_an_outage_error_then_the_run_stops_and_the_row_stays_pending(self):
        self.given([0, 1], fail={"insert": {f"quarantine|{report_id(0)}": [1, "ERROR: AuthorizationPermissionMismatch"]}},
                   r0=stored_report(0, ra=int64("bad")))
        result = self.sync()
        self.assertEqual(1, result.returncode)
        self.assertIn("fb_03BQ1F6Y2M7H0: could not be quarantined; it stays pending.", result.stdout)
        self.assertIn("Stopping the run: a table write failed with a sign-in, permission, rate-limit, network or server error", result.stdout)
        self.assertEqual([report_id(0), report_id(1)], [r["RowKey"] for r in self.state()["pending"]])
        self.assertEqual([], self.state()["issues"])

    def test_given_quarantine_writes_that_fail_otherwise_then_they_count_toward_the_failure_streak(self):
        bad = {f"r{n}": stored_report(n, ra=int64("bad")) for n in range(4)}
        fail = {"insert": {f"quarantine|{report_id(n)}": [1, "ERROR: The specified entity already exists"] for n in range(4)}}
        self.given(range(4), fail=fail, **bad)
        result = self.sync()
        self.assertEqual(1, result.returncode)
        self.assertIn("Stopping the run: 3 failures in a row", result.stdout)
        self.assertIn("Examined 3 pending row(s)", result.stdout)

    def test_given_an_attempt_record_that_fails_with_an_outage_error_then_the_run_stops(self):
        fail = {"create": {"fb_03BQ1F6Y2M7H0": [1, "HTTP 422: Validation Failed"]},
                "merge": {f"pending|{report_id(0)}": [1, "ERROR: ServerBusy"]}}
        self.given([0, 1], fail=fail)
        result = self.sync()
        self.assertEqual(1, result.returncode)
        self.assertIn("fb_03BQ1F6Y2M7H0: its failed attempt could not be recorded; it stays pending.", result.stdout)
        self.assertIn("Stopping the run: a table write failed", result.stdout)
        self.assertEqual([], self.state()["issues"])

    def test_given_an_attempt_count_stored_as_a_string_then_it_increments_and_the_row_is_quarantined_at_the_limit(self):
        for fc in ("2", "not a number"):
            with self.subTest(fc=fc):
                self.given([0, 1], fail={"create": {"fb_03BQ1F6Y2M7H0": [1, "HTTP 422: Validation Failed"]}})
                state = self.state()
                state["pending"][0] = pending_row(0, fc=fc)
                self.write(state)
                result = self.sync()
                self.assertIn("fb_03BQ1F6Y2M7H0: moved to the quarantine partition after 3 failed attempt(s)", result.stdout)
                self.assertEqual(3, self.state()["quarantine"][report_id(0)]["fc"])
                self.assertEqual(1, len(self.state()["issues"]))


if __name__ == "__main__":
    unittest.main()
