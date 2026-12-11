#!/usr/bin/env bash
# Checks that a release.yml run may release: the ref is a release tag (or main, for a dry run), the commit is on main,
# and CI passed for it. release.yml's first job runs it, and release-check-test.sh is its self-test.
#
# Usage: release-check.sh [--dry-run] <repository> <ref> <commit>
#   <repository>  owner/name
#   <ref>         the full ref the run started from (github.ref): refs/tags/v<version>, where <version> is a
#                 Semantic Versioning 2.0 version without build metadata (v0.2.0, v0.2.0-rc.1); with --dry-run,
#                 refs/heads/main as well
#   <commit>      the full SHA of the commit the run builds (github.sha)
#
# The commit is on main when GitHub's compare API reports main as identical to it or ahead of it. CI passed for it when
# GitHub Actions has at least one check run named "CI passed" for it, and the latest attempt of each one completed with
# success: a run that is still going, or failed, was cancelled or skipped, fails the check until it passes on a re-run.
# The ref is checked first, so a malformed tag makes no API call; then main, then CI.
#
# On success prints key=value lines on stdout, for $GITHUB_OUTPUT, and one summary line on stderr:
#   tag=<tag>              the tag; empty for a dry run from main
#   version=<version>      the tag without its v; empty for a dry run from main (MinVer's version applies)
#   prerelease=true|false  true when the version has a pre-release part (a - after the patch number)
# A failure prints one ::error:: line on stderr, nothing on stdout, and exits 1. Usage errors exit 64.
#
# Environment: RELEASE_CHECK_GH, the gh executable (default gh); the self-test points it at a fake. Needs jq.
set -euo pipefail

readonly CI_PASSED_JOB='CI passed'
# Semantic Versioning 2.0: no leading zeros in numeric identifiers, no empty identifiers. Build metadata (+...) isn't
# accepted: NuGet ignores it, so two tags would give packages of the same version.
readonly NUMBER='(0|[1-9][0-9]*)'
readonly IDENTIFIER='(0|[1-9][0-9]*|[0-9]*[A-Za-z-][0-9A-Za-z-]*)'
readonly TAG_PATTERN="^v$NUMBER\\.$NUMBER\\.$NUMBER(-$IDENTIFIER(\\.$IDENTIFIER)*)?\$"

gh_bin=${RELEASE_CHECK_GH:-gh}

fail() {
  echo "::error::release-check: $*" >&2
  exit 1
}

usage() {
  echo "usage: release-check.sh [--dry-run] <repository> <ref> <commit>" >&2
  exit 64
}

# jq with carriage returns removed (jq.exe on Windows writes CRLF).
json() {
  jq "$@" | tr -d '\r'
}

# A failed gh or jq call's own message goes into the one ::error:: line: last_error prints the last line it wrote.
scratch=$(mktemp -d)
trap 'rm -rf "$scratch"' EXIT
last_error() {
  tail -n 1 "$scratch/stderr" | tr -d '\r'
}

dry_run=false
if [ "${1:-}" = --dry-run ]; then
  dry_run=true
  shift
fi
[ $# -eq 3 ] || usage
repo=$1
ref=$2
sha=$3
if ! [[ $repo =~ ^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$ ]]; then
  fail "'$repo' isn't an owner/name repository."
fi
if ! [[ $sha =~ ^[0-9a-f]{40}$ ]]; then
  fail "'$sha' isn't a full commit SHA."
fi

# 1. The ref.
tag=""
version=""
prerelease=false
case $ref in
  refs/tags/*)
    tag=${ref#refs/tags/}
    if ! [[ $tag =~ $TAG_PATTERN ]]; then
      fail "tag '$tag' isn't a release tag: v<major>.<minor>.<patch>, optionally with a pre-release part (v0.2.0, v0.2.0-rc.1), with no leading zeros and no build metadata."
    fi
    version=${tag#v}
    if [[ $version == *-* ]]; then
      prerelease=true
    fi
    ;;
  refs/heads/main)
    if ! $dry_run; then
      fail "a release runs from a v* tag; a run from main must be a dry run."
    fi
    ;;
  *)
    fail "'$ref' is neither a release tag nor main: push a v* tag on main, or dispatch a dry run from main or a tag."
    ;;
esac

# 2. On main: main contains the commit.
if ! compare=$("$gh_bin" api "repos/$repo/compare/$sha...main" 2> "$scratch/stderr") \
  || ! status=$(printf '%s' "$compare" | json -r '.status // ""' 2> "$scratch/stderr"); then
  fail "couldn't compare $sha with main: $(last_error)"
fi
case $status in
  identical | ahead) ;;
  *) fail "$sha isn't on main (compare status '$status', not ahead or identical): releases are tagged on main." ;;
esac

# 3. CI passed. The default filter=latest lists the latest attempt of each workflow run's jobs; --paginate reads every
# page. Each run of the job is "<status>/<conclusion>", one per line.
if ! checks=$("$gh_bin" api --paginate "repos/$repo/commits/$sha/check-runs?per_page=100&filter=latest" \
  2> "$scratch/stderr") \
  || ! runs=$(printf '%s' "$checks" | json -r -s --arg name "$CI_PASSED_JOB" \
    '.[].check_runs[] | select(.app.slug == "github-actions" and .name == $name)
     | "\(.status)/\(.conclusion // "null")"' 2> "$scratch/stderr"); then
  fail "couldn't list the check runs of $sha: $(last_error)"
fi
if [ -z "$runs" ]; then
  fail "no GitHub Actions check run named '$CI_PASSED_JOB' for $sha: CI hasn't run on it."
fi
total=$(printf '%s\n' "$runs" | wc -l)
total=$((total + 0))
unsuccessful=$(printf '%s\n' "$runs" | grep -vx 'completed/success' || true)
if [ -n "$unsuccessful" ]; then
  count=$(printf '%s\n' "$unsuccessful" | wc -l)
  count=$((count + 0))
  verb=are
  if [ "$count" -eq 1 ]; then
    verb=is
  fi
  fail "$CI_PASSED_JOB hasn't succeeded for $sha: $count of $total runs $verb $(printf '%s\n' "$unsuccessful" | paste -sd, - | sed 's/,/, /g'). Wait for it, or re-run it until it passes."
fi

plural=s
if [ "$total" -eq 1 ]; then
  plural=""
fi
if [ -n "$tag" ]; then
  what=$tag
else
  what="main (dry run)"
fi
echo "release-check: $what at $sha is on main, and $CI_PASSED_JOB succeeded ($total run$plural)." >&2
echo "tag=$tag"
echo "version=$version"
echo "prerelease=$prerelease"
