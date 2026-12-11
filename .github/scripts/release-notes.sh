#!/usr/bin/env bash
# Prints the notes for a release: the `## [Unreleased]` section of the tagged commit's CHANGELOG.md. The version's own
# heading is added by the PR that follows the tag (docs/06-ci-cd-and-release.md, "Versioning"; ADR-0016), so at the tag
# the release's changes are still under Unreleased. release.yml runs it, and release-notes-test.sh is its self-test.
#
# Usage: release-notes.sh <changelog>
#
# The section is every line after the line `## [Unreleased]` (exactly that) up to the next level-2 heading (a line
# starting with `## `) or the end of the file, without its leading and trailing blank or whitespace-only lines. The
# lines are printed as they are. Fails with exit 1, one ::error:: line on stderr and nothing on stdout when the file
# can't be read, has no such heading or more than one, when the section is empty, or when the notes, final newline
# included, are longer than a GitHub release body may be (125,000 characters, counted as UTF-8 characters). Usage
# errors exit 64.
set -euo pipefail

readonly HEADING='## [Unreleased]'
readonly MAX_CHARACTERS=125000

fail() {
  echo "::error::release-notes: $*" >&2
  exit 1
}

if [ $# -ne 1 ]; then
  echo "usage: release-notes.sh <changelog>" >&2
  exit 64
fi
changelog=$1
if [ ! -f "$changelog" ] || [ ! -r "$changelog" ]; then
  fail "can't read $changelog."
fi

headings=$(LC_ALL=C awk -v heading="$HEADING" '$0 == heading { n++ } END { print n + 0 }' "$changelog")
if [ "$headings" -eq 0 ]; then
  fail "$changelog has no '$HEADING' heading (a line of exactly that text), so there are no notes for the release."
elif [ "$headings" -ne 1 ]; then
  fail "$changelog has $headings '$HEADING' headings; keep one."
fi

# The section's lines, from its first non-blank line to its last.
notes=$(LC_ALL=C awk -v heading="$HEADING" '
  $0 == heading { inside = 1; next }
  inside && /^## / { exit }
  inside {
    lines[++n] = $0
    if ($0 ~ /[^ \t]/) {
      if (!first) first = n
      last = n
    }
  }
  END { if (first) for (i = first; i <= last; i++) print lines[i] }' "$changelog")
if [ -z "$notes" ]; then
  fail "the '$HEADING' section of $changelog is empty: add the release's changes to it."
fi

characters=$(printf '%s\n' "$notes" | LC_ALL=C.UTF-8 wc -m)
characters=$((characters + 0))
if [ "$characters" -gt "$MAX_CHARACTERS" ]; then
  fail "the '$HEADING' section of $changelog is $characters characters, more than the $MAX_CHARACTERS a GitHub release body may hold: shorten it before tagging."
fi
printf '%s\n' "$notes"
