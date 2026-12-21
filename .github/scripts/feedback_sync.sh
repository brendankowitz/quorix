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
# Progress: no pending row can hold back the ones after it for more than MAX_ROW_ATTEMPTS runs.
# - A report that fails a local check (keys not in the API's form, an unknown kind, a value the title or body cannot
#   be built from) is marked `invalid`: the same row fails the same way every run, so its pending pointer moves at
#   once to the `quarantine` partition (keys and attempt count only; nothing of the report is published or logged).
# - Any other failure (an az or gh call, or an unexplained error) counts as an attempt on the pending row (`fc`); at
#   MAX_ROW_ATTEMPTS (default 3) the row is quarantined too. Until then these failures count toward
#   MAX_CONSECUTIVE_FAILURES (default 3), which stops the run so an outage the error text does not name cannot fail
#   through every row; invalid and quarantined rows never count toward it. An outage the text does not name can
#   therefore quarantine at most that many rows a run, after they failed in MAX_ROW_ATTEMPTS runs.
# - An az or gh error that names the platform rather than the row (sign-in, permission, rate limit, network, a server
#   error), marked `infrastructure`, stops the run at once. It still counts an attempt on the row (when the table can
#   be written), so a row whose own failure reads like an outage (GitHub's content-triggered secondary rate limit)
#   cannot stop every run for good. Once a row reaches MAX_ROW_ATTEMPTS it is quarantined and blamed, and the run
#   goes on; if the platform really is down, the next row's call stops it. The cost: a gh outage quarantines about
#   one row every MAX_ROW_ATTEMPTS runs, each with a warning.
# - Only issues created count toward MAX_REPORTS, so a failing row never uses up the cap.
# A quarantined row is moved back by hand (insert it into `pending` again) once the cause is fixed.
set -euo pipefail

max_consecutive_failures="${MAX_CONSECUTIVE_FAILURES:-3}"
max_row_attempts="${MAX_ROW_ATTEMPTS:-3}"
# Error text from az or gh that means the platform failed, not the report: sign-in and permission, throttling and
# rate limits, network failures and server errors. Matched case-insensitively against the failing call's stderr.
infrastructure_errors='HTTP (401|403|429|5[0-9][0-9])|rate limit|secondary rate|gh auth login|az login|authenticat|authoriz|permission|forbidden|unauthorized|throttl|ServerBusy|InternalError|ServiceUnavailable|OperationTimedOut|timed? ?out|could not resolve|name resolution|connection (refused|reset|aborted)|connection error|max retries exceeded|error connecting|unexpected EOF|TLS handshake|\((50[0-9])\)|status code:? 5[0-9][0-9]'

scripts=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)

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
# Every row read goes through the module's `rows`, which unwraps typed values ({"edm_type", "value"}).
fb() { jq -L "$scripts" "$@"; }

# Moves the current pending row ($pending, $id) to the quarantine partition with its attempt count ($1), so later
# runs no longer read it. Only the keys the API wrote are copied. A failure leaves the row pending for the next run.
quarantine() {
  local partition row
  partition=$(jq -r '.rp // ""' <<< "$pending")
  row=$(jq -r '.rr // ""' <<< "$pending")
  if entity insert --if-exists replace --entity "PartitionKey=quarantine" "RowKey=$id" "rp=$partition" "rr=$row" \
      "fc=$1" "fc@odata.type=Edm.Int32" > /dev/null \
    && entity delete --partition-key pending --row-key "$id" > /dev/null; then
    quarantined=$((quarantined + 1))
    echo "::warning::$what: moved to the quarantine partition after $1 failed attempt(s); it is no longer retried."
  else
    echo "::warning::$what: could not be quarantined; it stays pending."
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
    title=$(jq -r --arg prefix "$prefix" --arg ref "$ref" '"\($prefix): \(.su) [\($ref)]"' "$work/report.json" 2> /dev/null) \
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
      if grep -qx invalid "$marks"; then
        quarantine "$(jq -r 'if (.fc | type) == "number" then .fc + 1 else 1 end' <<< "$pending")"
      else
        attempts=$(jq -r 'if (.fc | type) == "number" then .fc + 1 else 1 end' <<< "$pending")
        if [ "$attempts" -ge "$max_row_attempts" ]; then
          # Failing in this many separate runs is the row's own fault, not an outage: it neither counts toward the
          # streak nor stops the run. If the platform really is down, the next row's call says so and stops it.
          quarantine "$attempts"
        else
          if ! grep -qx infrastructure "$marks"; then
            consecutive=$((consecutive + 1))
          fi
          if ! entity merge --if-match '*' --entity "PartitionKey=pending" "RowKey=$id" "fc=$attempts" "fc@odata.type=Edm.Int32" > /dev/null; then
            echo "::warning::$what: its failed attempt could not be recorded."
          fi
        fi
        if [ "$attempts" -lt "$max_row_attempts" ] && grep -qx infrastructure "$marks"; then
          stop="an az or gh call failed with a sign-in, permission, rate-limit, network or server error"
        elif [ "$consecutive" -ge "$max_consecutive_failures" ]; then
          stop="$consecutive reports in a row failed in an az or gh call or an unexplained error"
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
