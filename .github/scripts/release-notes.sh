#!/usr/bin/env bash
# Prints the notes for a release: the `## [Unreleased]` section of the tagged commit's CHANGELOG.md. The version's own
# heading is added by the PR that follows the tag (docs/06-ci-cd-and-release.md, "Versioning"; ADR-0016), so at the tag
# the release's changes are still under Unreleased. release.yml runs it, and release-notes-test.sh is its self-test.
#
# Usage: release-notes.sh <changelog> [<max-chars> <tag> <url>]
#
# The section is every line after the line `## [Unreleased]` (exactly that) up to the next level-2 heading (a line
# starting with `## `) or the end of the file, without its leading and trailing blank or whitespace-only lines. With
# only <changelog>, prints the whole section, its lines as they are (the release's release-notes-<tag>.md asset).
# With <max-chars> (GitHub's limit for a release body is 125,000), prints the release body: the section when it fits,
# final newline included; otherwise its first lines, whole, as many as fit with the trailer, dropping any heading or
# blank line the cut leaves last, then a blank line and the trailer, which links <url> (CHANGELOG.md at <tag>) and names
# the release-notes-<tag>.md asset. Characters are counted as UTF-8 characters.
# Fails with exit 1, one ::error:: line on stderr and nothing on stdout when the file can't be read, has no such
# heading or more than one, when the section is empty, or when a body must be cut but no line before the first
# over-long one is left to keep. Usage errors exit 64.
set -euo pipefail

readonly HEADING='## [Unreleased]'
readonly DROPPED_LAST='^([[:space:]]*|#+([[:space:]].*)?)$'

fail() {
  echo "::error::release-notes: $*" >&2
  exit 1
}

usage() {
  echo "usage: release-notes.sh <changelog> [<max-chars> <tag> <url>]" >&2
  exit 64
}

if [ $# -ne 1 ] && [ $# -ne 4 ]; then
  usage
fi
changelog=$1
if [ $# -eq 4 ]; then
  max=$2
  tag=$3
  url=$4
  [[ $max =~ ^[1-9][0-9]{0,8}$ ]] || usage
fi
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
if [ $# -eq 1 ] || [ "$((characters))" -le "$max" ]; then
  printf '%s\n' "$notes"
  exit 0
fi

# The cut body: whole lines while they fit next to the blank line and the trailer.
LC_ALL=C.UTF-8
trailer="The full notes are longer than a GitHub release allows: see [CHANGELOG.md at $tag]($url) and the attached release-notes-$tag.md."
room=$((max - ${#trailer} - 2))
kept=()
while IFS= read -r line; do
  if [ $((${#line} + 1)) -gt "$room" ]; then
    break
  fi
  kept+=("$line")
  room=$((room - ${#line} - 1))
done <<< "$notes"
while [ ${#kept[@]} -gt 0 ] && [[ ${kept[-1]} =~ $DROPPED_LAST ]]; do
  unset 'kept[-1]'
done
if [ ${#kept[@]} -eq 0 ]; then
  fail "the '$HEADING' section of $changelog is $((characters)) characters and can't be cut to fit $max characters: no line but headings and blank lines comes before its first line too long to fit with the trailer. Split that line."
fi
printf '%s\n' "${kept[@]}" "" "$trailer"
