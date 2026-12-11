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

# GitHub's limit for a release body: 125,000 characters, the final newline included.
# line <count> <character>: <count> copies of <character>.
line() {
  printf '%*s' "$1" '' | sed "s/ /$2/g"
}
changelog "## [Unreleased]
$(line 124999 x)
## Next"
run_script "$file"
expect "notes of exactly 125,000 characters are printed" \
  test "$status" -eq 0 -a "$output" = "$(line 124999 x)" -a -z "$errors"
changelog "## [Unreleased]
$(line 125000 x)
## Next"
run_script "$file"
fails_with "notes of 125,001 characters fail" "125001 characters, more than the 125000"
changelog "## [Unreleased]
$(line 124999 é)
## Next"
run_script "$file"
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
run_script "$file" "$file"
expect "two arguments are a usage error" test "$status" -eq 64 -a -z "$output"

if [ "$failures" -ne 0 ]; then
  echo "$failures release notes check(s) failed."
  exit 1
fi
echo "All release notes checks passed."
