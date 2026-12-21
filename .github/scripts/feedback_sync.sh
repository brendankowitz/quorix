#!/usr/bin/env bash
# Publishes pending feedback reports as GitHub issues: the "Publish pending reports" step of feedback-sync.yml, which
# documents the table layout, the identity and what the public log may show. Tested by test_feedback_sync.py with
# stand-ins for az and gh.
#
# Needs az signed in and gh authenticated, and in the environment: RESOURCE_GROUP, TABLE, MAX_REPORTS (issues created
# per run), PAGE_SIZE, MAX_EXAMINED, GH_REPO and RUNNER_TEMP.
#
# Each report runs in its own subshell with errexit on, so a failing command ends that report only. The outcome is
# read from marks the subshell writes, never from its exit code alone (a failing command can exit with any code):
# `created` once a new issue exists, then `completed` once the report row records it, or `skipped` for a pending row
# with nothing to publish. A non-zero exit, or a zero exit without `completed` or `skipped`, is a failure. Issues
# created count toward MAX_REPORTS whether or not their row was then recorded. The run goes on after a failure and
# exits 1 at the end.
#
# Progress and brakes (also listed in docs/features/feedback/readme.md):
# - Self-test first: the title and body builders run on a canned row shaped as az prints it (feedback_selftest.json).
#   If they fail, the run stops before reading any row, so a broken builder cannot mark the backlog invalid.
# - A report that fails a local check (keys not in the API's form, an unknown kind, a value the title or body cannot
#   be built from) is marked `invalid` and quarantined at once: its pending pointer moves to the `quarantine`
#   partition (keys and attempt count only; nothing of the report is published or logged). Invalid rows never count
#   toward the failure streak.
# - Any other failure (an az or gh call, or an unexplained error) records an attempt on the pending row (`fc`); at
#   MAX_ROW_ATTEMPTS (default 3) the row is quarantined. Until then it counts toward MAX_CONSECUTIVE_FAILURES (default
#   3) failures in a row, which stops the run, so an outage the error text does not name cannot fail through every row.
# - An az or gh error that names the platform (sign-in, permission, rate limit, network, a server error), marked
#   `infrastructure`, stops the run at once. It still records an attempt, so a row whose own failure reads like an
#   outage (GitHub's content-triggered secondary rate limit) cannot stop every run for good: at MAX_ROW_ATTEMPTS it is
#   quarantined and blamed, and the run goes on; if the platform really is down, the next row's call stops it.
# - At most MAX_QUARANTINE_PER_RUN (default 3) rows are quarantined a run. The next row that would be is left pending
#   and the run stops, so a fault the self-test does not catch (an az output change) quarantines at most that many
#   rows an hour, while real bad rows still leave a few a run.
# - A table write the loop itself makes (recording an attempt, quarantining) that fails stops the run when the error
#   names the platform, and otherwise counts toward the failure streak; the row stays pending.
# - Only issues created count toward MAX_REPORTS, so a failing row never uses up the cap.
# So no row holds back newer reports for more than MAX_ROW_ATTEMPTS runs, unless the quarantine limit or an outage
# stops runs first; either is reported as an error on every run it stops. A quarantined row is moved back by hand
# (insert it into `pending` again) once the cause is fixed.
set -euo pipefail

max_consecutive_failures="${MAX_CONSECUTIVE_FAILURES:-3}"
max_row_attempts="${MAX_ROW_ATTEMPTS:-3}"
max_quarantine="${MAX_QUARANTINE_PER_RUN:-3}"
# Error text from az or gh that means the platform failed, not the report: sign-in and permission, throttling and
# rate limits, network failures and server errors. Matched case-insensitively against the failing call's stderr.
infrastructure_errors='HTTP (401|403|429|5[0-9][0-9])|rate limit|secondary rate|gh auth login|az login|authenticat|authoriz|permission|forbidden|unauthorized|throttl|ServerBusy|InternalError|ServiceUnavailable|OperationTimedOut|timed? ?out|could not resolve|name resolution|connection (refused|reset|aborted)|connection error|max retries exceeded|error connecting|unexpected EOF|TLS handshake|\((50[0-9])\)|status code:? 5[0-9][0-9]'

scripts=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
# Every row read goes through the module's `rows`, which unwraps typed values ({"edm_type", "value"}).
fb() { jq -L "$scripts" "$@"; }

# shellcheck disable=SC2016 # The backticks in the expected body line are literal Markdown.
# The builders, on a known-good row as az prints it. The fixture is canned, not report text, so errors show in full.
selftest() {
  local report title body
  report=$(fb -c 'include "feedback"; rows | first' "$scripts/feedback_selftest.json") \
    && title=$(fb -r 'include "feedback"; issue_title("Bug"; "fb_SELFTEST")' <<< "$report") \
    && body=$(fb -r 'include "feedback"; issue_body("fb_SELFTEST"; "bug")' <<< "$report") \
    && [ "$title" = "Bug: Self-test report [fb_SELFTEST]" ] \
    && grep -qF -- '- Received: `2026-12-20T09:15:30Z`' <<< "$body" \
    && grep -qF -- '2. Call qx_digest without since.' <<< "$body"
}
if ! selftest; then
  echo "::error::The issue title or body builder fails on a known-good row; stopping before any row is read or quarantined."
  exit 1
fi

account=$(az storage account list --resource-group "$RESOURCE_GROUP" --query "[].name" --output tsv)
if [ "$(wc -w <<< "$account")" -ne 1 ]; then
  echo "::error::Expected exactly one storage account in $RESOURCE_GROUP."
  exit 1
fi
work="$RUNNER_TEMP/feedback"
mkdir -p "$work"
marks="$work/marks"
mark() { echo "$1" >> "$marks"; }

# Runs an az or gh call. On failure it passes the call's error on to the log as before, marks `infrastructure` when
# the error is the platform's, and returns the call's exit code.
cli() {
  local code=0 errors
  errors=$(mktemp "$work/cli.XXXXXX")
  "$@" 2> "$errors" || code=$?
  if [ "$code" -ne 0 ]; then
    cat "$errors" >&2
    if grep -Eqi -- "$infrastructure_errors" "$errors"; then
      mark infrastructure
    fi
  fi
  rm -f "$errors"
  return "$code"
}
entity() { cli az storage entity "$@" --account-name "$account" --auth-mode login --table-name "$TABLE" --only-show-errors; }

# Runs a table write the main loop makes for the current row. On failure it sets write_failure to `infrastructure`
# or `other` and returns 1. `marks` is local, so cli's marks land here and not in the row's own.
loop_write() {
  local marks="$work/write.marks"
  : > "$marks"
  if "$@"; then
    return 0
  fi
  if grep -qx infrastructure "$marks"; then write_failure=infrastructure; else write_failure=other; fi
  return 1
}

# After a failed loop_write: the row stays pending; a platform error stops the run, any other counts toward the streak.
write_failed() {
  echo "::warning::$what: $1; it stays pending."
  if [ "$write_failure" = infrastructure ]; then
    stop="a table write failed with a sign-in, permission, rate-limit, network or server error"
  else
    consecutive=$((consecutive + 1))
    if [ "$consecutive" -ge "$max_consecutive_failures" ]; then
      stop="$consecutive failures in a row in az or gh calls or unexplained errors"
    fi
  fi
}

# Moves the current pending row ($pending, $id) to the quarantine partition with its attempt count ($1), so later
# runs no longer read it. Only the keys the API wrote are copied. Past the run's quarantine limit the row stays
# pending and the run stops.
quarantine() {
  local partition row
  if [ "$quarantined" -ge "$max_quarantine" ]; then
    echo "::warning::$what: not quarantined: this run already quarantined $max_quarantine row(s); it stays pending."
    stop="the run reached its limit of $max_quarantine quarantined rows"
    return 0
  fi
  partition=$(jq -r '.rp // ""' <<< "$pending")
  row=$(jq -r '.rr // ""' <<< "$pending")
  if loop_write entity insert --if-exists replace --entity "PartitionKey=quarantine" "RowKey=$id" "rp=$partition" "rr=$row" \
      "fc=$1" "fc@odata.type=Edm.Int32" > /dev/null \
    && loop_write entity delete --partition-key pending --row-key "$id" > /dev/null; then
    quarantined=$((quarantined + 1))
    echo "::warning::$what: moved to the quarantine partition after $1 failed attempt(s); it is no longer retried."
  else
    write_failed "could not be quarantined"
  fi
}

# Publishes the report of one pending row ($pending, $id); see the header for how it reports its outcome.
publish_one() {
  local partition row ref status kind label prefix issue title url number written
  partition=$(jq -r '.rp' <<< "$pending")
  row=$(jq -r '.rr' <<< "$pending")
  # Keys the API wrote: refuse anything else rather than pass it on.
  if ! [[ "$id" =~ ^[0-9A-Za-z]{13}$ && "$partition" =~ ^(ag:[0-9A-Za-z]{13}|net:[0-9a-f]{32})$ && "$row" == "r:$id" ]]; then
    echo "::warning::Skipping a pending row whose keys are not in the expected form."
    mark invalid
    return 1
  fi

  ref="fb_$id"
  # A query, not a point read: an empty answer means the row is absent.
  entity query --filter "PartitionKey eq '$partition' and RowKey eq '$row'" --output json \
    | fb 'include "feedback"; rows | first // empty' > "$work/report.json"
  if [ ! -s "$work/report.json" ]; then
    # The API writes the pending row first; one older than an hour whose report never landed was refused.
    written=$(jq -r '.Timestamp // empty' <<< "$pending")
    if [ -n "$written" ] && [ $(( $(date -u +%s) - $(date -u -d "$written" +%s) )) -gt 3600 ]; then
      entity delete --partition-key pending --row-key "$id" > /dev/null
      echo "$ref: no report row; removed its pending row."
    fi
    mark skipped
    return 0
  fi

  status=$(jq -r '.st | tostring' "$work/report.json")
  if [ "$status" != "1" ]; then
    entity delete --partition-key pending --row-key "$id" > /dev/null
    echo "$ref: already published."
    mark skipped
    return 0
  fi

  kind=$(jq -r '.k | tostring' "$work/report.json")
  case "$kind" in
    1) label=bug; prefix=Bug ;;
    2) label=enhancement; prefix="Feature request" ;;
    3) label=question; prefix=Question ;;
    *) echo "::warning::$ref has an unknown kind; skipped."; mark invalid; return 1 ;;
  esac

  # Reuse the issue an earlier run created for this report, if any.
  issue=$(cli gh issue list --state all --label agent-report --search "\"$ref\" in:title" --json number,url,title --limit 5 \
    | jq -c --arg ref "[$ref]" 'map(select(.title | endswith($ref))) | first // empty')
  if [ -z "$issue" ]; then
    # jq's errors quote the input (report text, which the public log must not show), so they are replaced by a
    # fixed line; the failure still ends this report.
    # shellcheck disable=SC2016 # $prefix and $ref are jq variables.
    title=$(fb -r --arg prefix "$prefix" --arg ref "$ref" 'include "feedback"; issue_title($prefix; $ref)' "$work/report.json" 2> /dev/null) \
      || { echo "::warning::$ref: the title could not be built."; mark invalid; return 1; }
    # shellcheck disable=SC2016 # $ref and $kind are jq variables.
    fb -r --arg ref "$ref" --arg kind "$label" 'include "feedback"; issue_body($ref; $kind)' "$work/report.json" > "$work/body.md" 2> /dev/null \
      || { echo "::warning::$ref: the issue body could not be built from the report row (a malformed value)."; mark invalid; return 1; }
    url=$(cli gh issue create --title "$title" --body-file "$work/body.md" --label agent-report --label "$label")
    mark created
    number="${url##*/}"
    echo "$ref: opened issue #$number."
  else
    url=$(jq -r '.url' <<< "$issue")
    number=$(jq -r '.number' <<< "$issue")
    echo "$ref: issue #$number already exists."
  fi

  if ! [[ "$number" =~ ^[0-9]+$ && "$url" == "https://github.com/$GH_REPO/issues/$number" ]]; then
    echo "::warning::$ref: the issue URL is not in the expected form; not recorded."
    return 1
  fi

  entity merge --if-match '*' --entity "PartitionKey=$partition" "RowKey=$row" \
    "st=2" "st@odata.type=Edm.Int32" "nr=$number" "nr@odata.type=Edm.Int32" "iu=$url" > /dev/null
  entity delete --partition-key pending --row-key "$id" > /dev/null
  mark completed
}

created=0
completed=0
skipped=0
failed=0
quarantined=0
consecutive=0
stop=""
examined=0
last=""
# Row keys are time-sortable report IDs, so the partition is read oldest first, a page at a time, each page after the
# last row examined. Paging stops once MAX_REPORTS issues are created or the partition is exhausted. A failed page
# query stops the run: without it there is nothing to page from.
while [ -z "$stop" ] && [ "$created" -lt "$MAX_REPORTS" ] && [ "$examined" -lt "$MAX_EXAMINED" ]; do
  filter="PartitionKey eq 'pending'"
  if [ -n "$last" ]; then
    filter="$filter and RowKey gt '${last//\'/\'\'}'"
  fi
  # shellcheck disable=SC2016 # $max is a jq variable.
  entity query --filter "$filter" --num-results "$PAGE_SIZE" \
    --select RowKey rp rr fc Timestamp --output json \
    | fb -c --argjson max "$PAGE_SIZE" 'include "feedback"; rows[:$max][]' > "$work/pending.jsonl"
  if [ ! -s "$work/pending.jsonl" ]; then
    break
  fi

  while IFS= read -r pending <&3; do
    if [ "$created" -ge "$MAX_REPORTS" ]; then
      break
    fi
    id=$(jq -r '.RowKey' <<< "$pending")
    last="$id"
    examined=$((examined + 1))
    : > "$marks"
    # errexit is ignored inside a function called from a condition (if, ||), so the subshell is called with errexit
    # off out here and turns it on itself: a failing command ends the report, not the run.
    set +e
    (set -e; publish_one)
    code=$?
    set -e

    # The ID is printed only once it has the form the API writes.
    if [[ "$id" =~ ^[0-9A-Za-z]{13}$ ]]; then what="fb_$id"; else what="A pending row"; fi
    if grep -qx created "$marks"; then
      created=$((created + 1))
    fi
    if [ "$code" -eq 0 ] && grep -qx completed "$marks"; then
      completed=$((completed + 1))
      consecutive=0
    elif [ "$code" -eq 0 ] && grep -qx skipped "$marks"; then
      skipped=$((skipped + 1))
      consecutive=0
    else
      failed=$((failed + 1))
      if grep -qx created "$marks"; then
        echo "::warning::$what: its issue was created but the report was not marked published (exit $code); the next run reuses the issue."
      else
        echo "::warning::$what: not published (exit $code)."
      fi
      # shellcheck disable=SC2016 # $max is a jq variable.
      attempts=$(fb -r --argjson max "$max_row_attempts" 'include "feedback"; attempt($max)' <<< "$pending")
      if grep -qx invalid "$marks" || [ "$attempts" -ge "$max_row_attempts" ]; then
        # The row's own fault (a failed local check, or failing in this many separate runs), not an outage: it does
        # not count toward the streak or stop the run. If the platform really is down, the next row's call says so.
        quarantine "$attempts"
      else
        if ! grep -qx infrastructure "$marks"; then
          consecutive=$((consecutive + 1))
        fi
        if ! loop_write entity merge --if-match '*' --entity "PartitionKey=pending" "RowKey=$id" "fc=$attempts" "fc@odata.type=Edm.Int32" > /dev/null; then
          write_failed "its failed attempt could not be recorded"
        fi
        if [ -z "$stop" ] && grep -qx infrastructure "$marks"; then
          stop="an az or gh call failed with a sign-in, permission, rate-limit, network or server error"
        elif [ -z "$stop" ] && [ "$consecutive" -ge "$max_consecutive_failures" ]; then
          stop="$consecutive failures in a row in az or gh calls or unexplained errors"
        fi
      fi
      if [ -n "$stop" ]; then
        echo "::error::Stopping the run: $stop. The remaining reports wait for the next run."
        break
      fi
    fi
  done 3< "$work/pending.jsonl"
done

rm -rf "$work"
echo "Examined $examined pending row(s); created $created issue(s); completed $completed report(s); skipped $skipped; $failed failed; $quarantined quarantined."
if [ "$failed" -gt 0 ]; then
  exit 1
fi
