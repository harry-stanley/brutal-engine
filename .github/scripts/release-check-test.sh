#!/usr/bin/env bash
# Self-test for release-check.sh. The tier job runs it, and release.yml runs it before the script gates a release, so a
# broken check fails loudly instead of letting a release through. No network: a fake gh serves API answers shaped like
# the real ones (the fields the script reads) out of a temporary directory, and logs every call.
set -euo pipefail

if ! command -v jq > /dev/null; then
  echo "FAIL  jq is required (it is preinstalled on GitHub's runners)"
  exit 1
fi

script="$(cd "$(dirname "$0")" && pwd)/release-check.sh"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
failures=0
case_number=0

readonly REPO=harry-stanley/brutal-engine
readonly SHA=79691b07ec58a19d7533d40e03a220627584c912
readonly COMPARE="repos/$REPO/compare/$SHA...main"
readonly CHECKS="repos/$REPO/commits/$SHA/check-runs?per_page=100&filter=latest"

# The fake gh: `gh api [--paginate] <path>` prints the fixture file named after the path (page 1), or fails like a 404.
# With --paginate it then prints the fixture's further pages (<file>.page2, ...) one after another, as gh does when it
# follows the Link header: each page is its own JSON object. A check-runs list can span pages, and a caller that reads
# only page 1 judges the commit on part of its runs, so the fake rejects a check-runs call without --paginate outright.
cat > "$work/gh" << 'EOF'
#!/usr/bin/env bash
set -euo pipefail
echo "$*" >> "$FAKE_GH_DIR/calls"
[ "$1" = api ] || exit 2
shift
paginate=false
if [ "$1" = --paginate ]; then
  paginate=true
  shift
fi
[ $# -eq 1 ] || exit 2
if [[ $1 == */check-runs* ]] && ! $paginate; then
  echo "gh (fake): a check-runs request without --paginate reads only the first page" >&2
  exit 3
fi
file="$FAKE_GH_DIR/$(printf '%s' "$1" | tr '/?=&' '____')"
if [ ! -f "$file" ]; then
  echo "gh: Not Found (HTTP 404)" >&2
  exit 1
fi
cat "$file"
if $paginate; then
  page=2
  while [ -f "$file.page$page" ]; do
    cat "$file.page$page"
    page=$((page + 1))
  done
fi
EOF
chmod +x "$work/gh"

# Starts a case with no fixtures.
fresh() {
  tree="$work/case$((++case_number))"
  mkdir -p "$tree"
  : > "$tree/calls"
}

# serve <path> <json> [<page>]: the fake's answer to `gh api <path>` (page 1, or the given page).
serve() {
  local file
  file="$tree/$(printf '%s' "$1" | tr '/?=&' '____')"
  if [ -n "${3:-}" ]; then
    file="$file.page$3"
  fi
  printf '%s\n' "$2" > "$file"
}

# on_main <status>: the compare API's answer for <commit>...main.
on_main() {
  serve "$COMPARE" "{\"status\":\"$1\",\"ahead_by\":3,\"behind_by\":0,\"total_commits\":3}"
}

# run <name> <status> <conclusion> [<app>]: one check run, as the check-runs API lists it.
run() {
  local conclusion=null
  if [ "$3" != null ]; then
    conclusion="\"$3\""
  fi
  printf '{"name":"%s","status":"%s","conclusion":%s,"app":{"slug":"%s"},"html_url":"https://github.com/%s/actions/runs/1/job/2"}' \
    "$1" "$2" "$conclusion" "${4:-github-actions}" "$REPO"
}

# checks <run>... [-- <page 2 run>...]: the check-runs pages for the commit.
checks() {
  local first=() second=() target=first
  for item in "$@"; do
    if [ "$item" = -- ]; then
      target=second
    elif [ "$target" = first ]; then
      first+=("$item")
    else
      second+=("$item")
    fi
  done
  local joined
  joined=$(IFS=,; printf '%s' "${first[*]}")
  serve "$CHECKS" "{\"total_count\":$#,\"check_runs\":[$joined]}"
  if [ "${#second[@]}" -ne 0 ]; then
    joined=$(IFS=,; printf '%s' "${second[*]}")
    serve "$CHECKS" "{\"total_count\":$#,\"check_runs\":[$joined]}" 2
  fi
}

# A green commit on main: a push run of ci.yml where CI passed succeeded and the jobs its tier skipped are "skipped",
# next to a failed check of another workflow and another app's failed "CI passed". None of them but CI passed counts.
green() {
  on_main ahead
  checks "$(run "Select CI tier" completed success)" "$(run Format completed skipped)" \
    "$(run 'Build and test (${{ matrix.os }})' completed skipped)" "$(run "CI passed" completed success)" \
    "$(run "CI passed" completed failure some-other-app)" "$(run "CodeQL (csharp)" completed failure)"
}

# run_script <arguments...>: runs release-check.sh with the fake gh. Sets status, output (stdout), errors (stderr)
# and calls (the fake's log).
run_script() {
  status=0
  output=$(RELEASE_CHECK_GH="$work/gh" FAKE_GH_DIR="$tree" bash "$script" "$@" 2> "$tree/stderr") || status=$?
  errors=$(cat "$tree/stderr")
  calls=$(cat "$tree/calls")
}

expect() {
  local description=$1
  shift
  if "$@"; then
    echo "ok    $description"
  else
    echo "FAIL  $description"
    echo "      exit $status; stdout:"
    printf '%s\n' "$output" | sed 's/^/        /'
    echo "      stderr:"
    printf '%s\n' "$errors" | sed 's/^/        /'
    echo "      gh calls:"
    printf '%s\n' "$calls" | sed 's/^/        /'
    failures=$((failures + 1))
  fi
}

# fails_with <description> <text> <calls>: the case failed with exit 1, printed nothing on stdout (so nothing reaches
# $GITHUB_OUTPUT), printed exactly one line on stderr, an ::error:: line containing <text>, and made exactly <calls>.
fails_with() {
  expect "$1" test "$status" -eq 1 -a -z "$output" -a "$(printf '%s\n' "$errors" | wc -l)" -eq 1 \
    -a "${errors#::error::release-check: }" != "$errors" -a "${errors/"$2"/}" != "$errors" -a "$calls" = "$3"
}

nl=$'\n'
readonly ALL_CALLS="api $COMPARE${nl}api --paginate $CHECKS"

# Passing: a release tag, a pre-release tag, dry runs.
fresh; green; run_script "$REPO" refs/tags/v0.2.0 "$SHA"
expect "a release tag on main whose CI passed prints the tag, the version and prerelease=false" \
  test "$status" -eq 0 -a "$output" = "tag=v0.2.0${nl}version=0.2.0${nl}prerelease=false" -a "$calls" = "$ALL_CALLS"
expect "a pass names the tag, the commit and the runs on stderr, without an error" \
  test "$errors" = "release-check: v0.2.0 at $SHA is on main, and CI passed succeeded (1 run)."
fresh; green; on_main identical; run_script "$REPO" refs/tags/v0.2.0 "$SHA"
expect "main's head itself is on main" test "$status" -eq 0 -a "$output" = "tag=v0.2.0${nl}version=0.2.0${nl}prerelease=false"
fresh; green; run_script "$REPO" refs/tags/v0.2.0-rc.1 "$SHA"
expect "a pre-release tag prints prerelease=true" \
  test "$status" -eq 0 -a "$output" = "tag=v0.2.0-rc.1${nl}version=0.2.0-rc.1${nl}prerelease=true" -a "$calls" = "$ALL_CALLS"
fresh; green; run_script --dry-run "$REPO" refs/heads/main "$SHA"
expect "a dry run from main checks the commit and prints no tag or version" \
  test "$status" -eq 0 -a "$output" = "tag=${nl}version=${nl}prerelease=false" -a "$calls" = "$ALL_CALLS"
expect "a dry run from main says so on stderr" \
  test "$errors" = "release-check: main (dry run) at $SHA is on main, and CI passed succeeded (1 run)."
fresh; green; run_script --dry-run "$REPO" refs/tags/v1.0.0-beta.2 "$SHA"
expect "a dry run from a tag checks the tag too" \
  test "$status" -eq 0 -a "$output" = "tag=v1.0.0-beta.2${nl}version=1.0.0-beta.2${nl}prerelease=true" -a "$calls" = "$ALL_CALLS"

# Well-formed tags: SemVer 2.0 versions without build metadata, after a v.
for tag in v0.0.0 v10.20.30 v1.0.0-alpha v1.0.0-alpha.1 v1.0.0-0.3.7 v1.0.0-x.7.z.92 v1.0.0-alpha-a.b-c v1.0.0-0a.1 \
  v1.0.0--; do
  fresh; green; run_script "$REPO" "refs/tags/$tag" "$SHA"
  expect "$tag is a release tag" test "$status" -eq 0 -a "$output" != "${output#"tag=$tag${nl}version=${tag#v}$nl"}"
done

# Malformed tags fail before any API call.
for tag in v0.2 v0.2.0.1 0.2.0 V0.2.0 v01.2.0 v0.02.0 v0.2.00 v0.2.0- v0.2.0-rc..1 v0.2.0-rc.01 v0.2.0-.rc \
  v0.2.0+build.1 v0.2.0-rc.1+build.1 v0.2.0_rc.1 "v0.2.0 " vx.y.z v; do
  fresh; green; run_script "$REPO" "refs/tags/$tag" "$SHA"
  fails_with "'$tag' isn't a release tag" "tag '$tag' isn't a release tag" ""
done

# Refs: only a tag releases; main only in a dry run.
fresh; green; run_script "$REPO" refs/heads/main "$SHA"
fails_with "a run from main without --dry-run fails before any API call" "a run from main must be a dry run" ""
fresh; green; run_script --dry-run "$REPO" refs/heads/feature "$SHA"
fails_with "a dry run from another branch fails" "'refs/heads/feature' is neither a release tag nor main" ""
fresh; green; run_script --dry-run "$REPO" refs/heads/main-old "$SHA"
fails_with "a branch whose name starts with main isn't main" "'refs/heads/main-old' is neither a release tag nor main" ""
fresh; green; run_script "$REPO" refs/pull/7/merge "$SHA"
fails_with "a pull request ref fails" "'refs/pull/7/merge' is neither a release tag nor main" ""

# The commit must be on main.
for compare_status in behind diverged; do
  fresh; green; on_main "$compare_status"; run_script "$REPO" refs/tags/v0.2.0 "$SHA"
  fails_with "a tag on a commit main is $compare_status of fails, before CI is read" \
    "$SHA isn't on main (compare status '$compare_status', not ahead or identical)" "api $COMPARE"
done
fresh; checks "$(run "CI passed" completed success)"; run_script "$REPO" refs/tags/v0.2.0 "$SHA"
fails_with "a compare API error fails, with gh's message" "couldn't compare $SHA with main: gh: Not Found (HTTP 404)" \
  "api $COMPARE"
fresh; green; serve "$COMPARE" '{"status":'; run_script "$REPO" refs/tags/v0.2.0 "$SHA"
fails_with "a malformed compare answer fails, with jq's message" "couldn't compare $SHA with main: jq: parse error" \
  "api $COMPARE"
fresh; green; serve "$COMPARE" '{"ahead_by":3}'; run_script "$REPO" refs/tags/v0.2.0 "$SHA"
fails_with "a compare answer without a status fails" "$SHA isn't on main (compare status '', not ahead or identical)" \
  "api $COMPARE"

# CI passed must have succeeded: every GitHub Actions check run of that name, in its latest attempt.
for state in "in_progress null" "queued null" "completed failure" "completed cancelled" "completed skipped" \
  "completed timed_out"; do
  read -r run_status conclusion <<< "$state"
  fresh; green; checks "$(run "CI passed" "$run_status" "$conclusion")"; run_script "$REPO" refs/tags/v0.2.0 "$SHA"
  fails_with "CI passed $run_status/$conclusion fails" \
    "CI passed hasn't succeeded for $SHA: 1 of 1 runs is $run_status/$conclusion" "$ALL_CALLS"
done
fresh; green
checks "$(run "Select CI tier" completed success)" "$(run "CI passed" completed success)" -- \
  "$(run "CI passed" completed failure)" "$(run "Select CI tier" completed success)"
run_script "$REPO" refs/tags/v0.2.0 "$SHA"
fails_with "a failed CI passed on the second page fails" \
  "CI passed hasn't succeeded for $SHA: 1 of 2 runs is completed/failure" "$ALL_CALLS"
fresh; green
checks "$(run "CI passed" completed success)" "$(run "CI passed" completed failure)" "$(run "CI passed" in_progress null)"
run_script "$REPO" refs/tags/v0.2.0 "$SHA"
fails_with "every run that didn't succeed is named" \
  "CI passed hasn't succeeded for $SHA: 2 of 3 runs are completed/failure, in_progress/null" "$ALL_CALLS"
fresh; green
checks "$(run "CI passed" completed success)" -- "$(run "CI passed" completed success)"
run_script "$REPO" refs/tags/v0.2.0 "$SHA"
expect "two successful CI passed runs, one per page, pass" \
  test "$status" -eq 0 -a "$output" = "tag=v0.2.0${nl}version=0.2.0${nl}prerelease=false" \
  -a "$errors" = "release-check: v0.2.0 at $SHA is on main, and CI passed succeeded (2 runs)."
fresh; green; checks "$(run "Select CI tier" completed success)" "$(run Format completed skipped)"
run_script "$REPO" refs/tags/v0.2.0 "$SHA"
fails_with "no CI passed run fails" "no GitHub Actions check run named 'CI passed' for $SHA" "$ALL_CALLS"
fresh; green; checks "$(run "CI passed" completed success some-other-app)"; run_script "$REPO" refs/tags/v0.2.0 "$SHA"
fails_with "a CI passed run from another app doesn't count" \
  "no GitHub Actions check run named 'CI passed' for $SHA" "$ALL_CALLS"
fresh; green; checks "$(run "CI passed (old)" completed success)" "$(run "ci passed" completed success)"
run_script "$REPO" refs/tags/v0.2.0 "$SHA"
fails_with "only the exact name counts" "no GitHub Actions check run named 'CI passed' for $SHA" "$ALL_CALLS"
fresh; on_main ahead; run_script "$REPO" refs/tags/v0.2.0 "$SHA"
fails_with "a check-runs API error fails, with gh's message" \
  "couldn't list the check runs of $SHA: gh: Not Found (HTTP 404)" "$ALL_CALLS"
fresh; green; serve "$CHECKS" '{"check_runs":[{"name":'; run_script "$REPO" refs/tags/v0.2.0 "$SHA"
fails_with "a malformed check-runs answer fails, with jq's message" \
  "couldn't list the check runs of $SHA: jq: parse error" "$ALL_CALLS"

# Arguments.
fresh; green; run_script "harry-stanley" refs/tags/v0.2.0 "$SHA"
fails_with "a repository that isn't owner/name fails" "'harry-stanley' isn't an owner/name repository" ""
for commit in "${SHA:0:7}" "${SHA^^}" "${SHA}0" ""; do
  fresh; green; run_script "$REPO" refs/tags/v0.2.0 "$commit"
  fails_with "'$commit' isn't a full commit SHA" "'$commit' isn't a full commit SHA" ""
done
fresh; green
for arguments in "" "$REPO refs/tags/v0.2.0" "$REPO refs/tags/v0.2.0 $SHA extra" "--bogus $REPO refs/tags/v0.2.0 $SHA" \
  "--dry-run --dry-run $REPO refs/heads/main $SHA"; do
  read -r -a words <<< "$arguments"
  run_script "${words[@]+"${words[@]}"}"
  expect "'$arguments' is a usage error" test "$status" -eq 64 -a -z "$output" -a -z "$calls"
done

if [ "$failures" -ne 0 ]; then
  echo "$failures release check(s) failed."
  exit 1
fi
echo "All release checks passed."
