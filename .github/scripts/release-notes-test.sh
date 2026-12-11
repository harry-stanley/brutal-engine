#!/usr/bin/env bash
# Self-test for release-notes.sh. The tier job runs it, and release.yml runs it before the script picks a release's
# notes, so a broken extraction fails loudly instead of publishing the wrong section. Each case writes a scratch
# CHANGELOG.md and compares the script's exit code, standard output and error lines.
set -euo pipefail

script="$(cd "$(dirname "$0")" && pwd)/release-notes.sh"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
failures=0
case_number=0

# changelog <text>: a fresh case whose CHANGELOG.md is <text> plus a final newline.
changelog() {
  file="$work/case$((++case_number)).md"
  printf '%s\n' "$1" > "$file"
}

# run_script <arguments...>: sets status, output (stdout) and errors (stderr).
run_script() {
  status=0
  output=$(bash "$script" "$@" 2> "$work/stderr") || status=$?
  errors=$(cat "$work/stderr")
}

# expect <description> <condition...>: one check, passing if the condition (a command) succeeds.
expect() {
  local description=$1
  shift
  if "$@"; then
    echo "ok    $description"
  else
    echo "FAIL  $description"
    echo "      exit $status; stdout:"
    printf '%s\n' "$output" | head -n 20 | sed 's/^/        /'
    echo "      stderr:"
    printf '%s\n' "$errors" | head -n 20 | sed 's/^/        /'
    failures=$((failures + 1))
  fi
}

# fails_with <description> <text>: the case failed with exit 1, printed nothing on stdout, and printed exactly one
# line on stderr, an ::error:: line containing <text>.
fails_with() {
  expect "$1" test "$status" -eq 1 -a -z "$output" -a "$(printf '%s\n' "$errors" | wc -l)" -eq 1 \
    -a "${errors#::error::release-notes: }" != "$errors" -a "${errors/"$2"/}" != "$errors"
}

nl=$'\n'

# The section, and only the section: everything up to the next level-2 heading, whatever that heading says.
readonly SECTION="### Added

- First entry, with \`code\`, a \$HOME, a %s and a backslash \\n kept as written.
  - A nested entry, indented.
	A tab-indented line and a line with trailing spaces:   

#### A deeper heading stays in the section
##Not a heading: no space after the hashes.


### Fixed

- Last entry."
changelog "# Changelog

Preamble with a [link](docs/06-ci-cd-and-release.md).

## [Unreleased]

$SECTION

## Next: 0.3.0 (not in the next release)

- Next milestone's entry.

## [0.1.0-alpha] - 2026-11-26

### Added

- Released entry."
run_script "$file"
expect "the section is printed exactly, up to the next ## heading and without it" \
  test "$status" -eq 0 -a "$output" = "$SECTION" -a -z "$errors"
expect "the next heading and what follows it aren't printed" \
  test "${output/Next: 0.3.0/}" = "$output" -a "${output/Next milestone/}" = "$output" -a "${output/Released entry/}" = "$output"

changelog "## [Unreleased]
- Only entry.
## [0.1.0-alpha] - 2026-11-26
- Released entry."
run_script "$file"
expect "a section followed directly by a version heading stops there" \
  test "$status" -eq 0 -a "$output" = "- Only entry." -a -z "$errors"

changelog "# Changelog

## [0.1.0-alpha] - 2026-11-26

- Released entry.

## [Unreleased]

### Added

- Last section of the file.

[Unreleased]: https://example.com/compare"
run_script "$file"
expect "a section after a version section, with no heading after it, runs to the end of the file" \
  test "$status" -eq 0 -a "$output" = "### Added${nl}${nl}- Last section of the file.${nl}${nl}[Unreleased]: https://example.com/compare" \
  -a -z "$errors"

changelog "## [Unreleased]
  
	
- Entry between blank and whitespace-only lines.

   
## Next"
run_script "$file"
expect "leading and trailing blank and whitespace-only lines are trimmed" \
  test "$status" -eq 0 -a "$output" = "- Entry between blank and whitespace-only lines." -a -z "$errors"

# Failures: no heading, two headings, an empty section.
changelog "# Changelog

## Next: 0.3.0

- Entry."
run_script "$file"
fails_with "a changelog without the heading fails" "has no '## [Unreleased]' heading"
for heading in '## Unreleased' '### [Unreleased]' '## [Unreleased] - 2026-12-12' '## [unreleased]' ' ## [Unreleased]'; do
  changelog "$heading

- Entry."
  run_script "$file"
  fails_with "'$heading' isn't the heading" "has no '## [Unreleased]' heading"
done
changelog "## [Unreleased]

- First.

## [Unreleased]

- Second."
run_script "$file"
fails_with "two headings fail" "has 2 '## [Unreleased]' headings"
changelog "## [Unreleased]
## Next: 0.3.0

- Next milestone's entry."
run_script "$file"
fails_with "a section with no lines fails" "the '## [Unreleased]' section of $file is empty"
changelog "# Changelog

## [Unreleased]

  
	

## [0.1.0-alpha] - 2026-11-26

- Released entry."
run_script "$file"
fails_with "a section of blank and whitespace-only lines fails" "the '## [Unreleased]' section of $file is empty"
changelog "# Changelog

## [Unreleased]"
run_script "$file"
fails_with "a heading at the end of the file fails" "the '## [Unreleased]' section of $file is empty"

# line <count> <character>: <count> copies of <character>.
line() {
  printf '%*s' "$1" '' | sed "s/ /$2/g"
}
changelog "## [Unreleased]
$(line 125000 x)
## Next"
run_script "$file"
expect "the full section has no length limit" test "$status" -eq 0 -a "$output" = "$(line 125000 x)" -a -z "$errors"

# The release body (<max-chars> <tag> <url>): the section when it fits, final newline included; otherwise whole lines
# from its top, no heading or blank line last, then a blank line and the trailer.
readonly URL=https://github.com/o/r/blob/v0.2.0/CHANGELOG.md
readonly TRAILER="The full notes are longer than a GitHub release allows: see [CHANGELOG.md at v0.2.0]($URL) and the attached release-notes-v0.2.0.md."
body() {
  run_script "$file" "$1" v0.2.0 "$URL"
}
length() {
  printf '%s\n' "$output" | LC_ALL=C.UTF-8 wc -m
}
changelog "## [Unreleased]

$SECTION

## Next"
body 125000
expect "a section under the limit is the body, unchanged and without the trailer" \
  test "$status" -eq 0 -a "$output" = "$SECTION" -a -z "$errors"
body 290
cut=${output%"$nl$nl$TRAILER"}
expect "a section over the limit (291 characters, 290 allowed) is cut at a line boundary, with the trailer, within it" \
  test "$status" -eq 0 -a "$cut" != "$output" -a -n "$cut" -a "${SECTION#"$cut$nl"}" != "$SECTION" \
  -a "$(($(length)))" -le 290 -a "${cut%kept as written.}" != "$cut"
readonly L1="- $(line 300 a)" L2="- $(line 500 b)"
changelog "## [Unreleased]
$L1
$L2
## Next"
body 806
expect "a section of exactly the limit (806 characters) is the body, unchanged" \
  test "$status" -eq 0 -a "$output" = "$L1$nl$L2"
body 805
expect "a section one character over the limit is cut" \
  test "$status" -eq 0 -a "$output" = "$L1$nl$nl$TRAILER" -a "$(($(length)))" -le 805
changelog "## [Unreleased]
$L1
$L2
- $(line 300 c)
## Next"
fill=$((302 + 1 + 502 + 1 + 1 + ${#TRAILER} + 1))
body "$fill"
expect "a cut body may fill the limit exactly" \
  test "$status" -eq 0 -a "$output" = "$L1$nl$L2$nl$nl$TRAILER" -a "$(($(length)))" -eq "$fill"
body $((fill - 1))
expect "a cut body one character short of a line leaves the line out" test "$status" -eq 0 -a "$output" = "$L1$nl$nl$TRAILER"
# The same cut in multi-byte text, with a multi-byte tag: lines and trailer are counted in characters, by the script's
# own locale whatever the caller's (LC_ALL=C).
readonly E1="- $(line 300 é)" E2="- $(line 500 é)" E_TAG=v0.2.0-é
readonly E_TRAILER="The full notes are longer than a GitHub release allows: see [CHANGELOG.md at $E_TAG]($URL) and the attached release-notes-$E_TAG.md."
changelog "## [Unreleased]
$E1
$E2
- $(line 300 é)"
for locale in C.UTF-8 C; do
  LC_ALL=$locale run_script "$file" $((fill + 4)) "$E_TAG" "$URL"
  expect "a cut body of multi-byte lines and tag fills the limit exactly, in characters (LC_ALL=$locale)" \
    test "$status" -eq 0 -a "$output" = "$E1$nl$E2$nl$nl$E_TRAILER"
done
changelog "## [Unreleased]
- a

###

- $(line 300 z)"
body $((${#TRAILER} + 2 + 16 + 5))
expect "a bare ### heading and blank lines the cut leaves last are dropped" test "$status" -eq 0 -a "$output" = "- a$nl$nl$TRAILER"
changelog "## [Unreleased]
$(line 300 x)
- Short."
body 250
fails_with "a first line too long for the body fails" "can't be cut to fit 250 characters"
changelog "## [Unreleased]
### Added
$(line 300 x)"
body 250
fails_with "a heading before a line too long for the body fails" "can't be cut to fit 250 characters"
changelog "## [Unreleased]
$(line 124999 é)
## Next"
body 125000
expect "the limit counts characters, not bytes (125,000 characters of which 124,999 take two bytes)" \
  test "$status" -eq 0 -a "$output" = "$(line 124999 é)" -a -z "$errors"

# Input and usage errors.
run_script "$work/missing.md"
fails_with "a missing file fails" "can't read $work/missing.md"
run_script "$work"
fails_with "a directory fails" "can't read $work"
run_script
expect "no argument is a usage error" test "$status" -eq 64 -a -z "$output"
changelog "## [Unreleased]
- Entry."
for arguments in "2" "2 v0.2.0" "12a v0.2.0 $URL" "0 v0.2.0 $URL" "2 v0.2.0 $URL extra"; do
  read -r -a words <<< "$arguments"
  run_script "$file" "${words[@]}"
  expect "'<changelog> $arguments' is a usage error" test "$status" -eq 64 -a -z "$output"
done

if [ "$failures" -ne 0 ]; then
  echo "$failures release notes check(s) failed."
  exit 1
fi
echo "All release notes checks passed."
