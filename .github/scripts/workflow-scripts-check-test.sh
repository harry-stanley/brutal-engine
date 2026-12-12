#!/usr/bin/env bash
# Self-test for workflow-scripts-check.sh. The tier job runs it before the check itself, so a broken extractor fails
# loudly instead of passing workflows it never read. Each case writes a scratch workflow and compares the script's
# exit code, standard output and ::error:: lines.
set -euo pipefail

script="$(cd "$(dirname "$0")" && pwd)/workflow-scripts-check.sh"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
failures=0

# run_script <arguments...>: sets status, output (stdout) and errors (stderr).
run_script() {
  status=0
  output=$(bash "$script" "$@" 2> "$work/stderr") || status=$?
  errors=$(cat "$work/stderr")
}

# check_workflow <name>: runs the script over $work/<name>.yml, written from standard input.
check_workflow() {
  file="$work/$1.yml"
  cat > "$file"
  run_script "$file"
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

# passes <description> <blocks>: exit 0, no stderr, and the ok line counting <blocks> run blocks.
passes() {
  expect "$1" test "$status" -eq 0 -a -z "$errors" -a "$output" = "ok    $file: $2 run blocks pass bash -n"
}

# fails_with <description> <text>: exit 1, no ok line, and exactly one stderr line, an ::error:: line for this file
# containing <text>.
fails_with() {
  expect "$1" test "$status" -eq 1 -a -z "$output" -a "$(printf '%s\n' "$errors" | wc -l)" -eq 1 \
    -a "${errors#"::error::$file"}" != "$errors" -a "${errors/"$2"/}" != "$errors"
}

# Every shape the extractor reads, valid: literal and folded block scalars with each chomping indicator, a plain
# one-line value, run: as the step's first key, an unnamed step, a heredoc, comments, block scalars of other keys
# (never checked), lists and a job's bash default.
check_workflow valid << 'YAML'
name: Valid
on:
  workflow_dispatch:
    inputs:
      note:
        description: |
          Not a script: it's never checked, "even unbalanced.
defaults:
  run:
    shell: bash
jobs:
  first:
    name: First job
    runs-on: ${{ matrix.os }}
    strategy:
      matrix:
        os: [ubuntu-24.04]
        include:
          - os: windows-2025
    defaults:
      run:
        shell: bash
    steps:
      - uses: actions/checkout@v4
        with:
          sparse-checkout: |
            .github/scripts
      # A comment between steps, with an apostrophe: it's not a script.
      - name: Plain
        run: bash .github/scripts/ci-tier-test.sh
      - run: |
          set -euo pipefail
          echo "Run as the first key"

          python3 - << 'EOF'
          print("it's a heredoc")
          EOF
        name: Literal
      - name: Kept
        shell: bash
        run: |-
          if [ -n "${HOME:-}" ]; then
            echo "strip chomping"
          fi
      - name: Folded
        run: >-
          dotnet test
          --results-directory "TestResults"

          if true; then echo paragraph; fi
            if true; then echo more-indented; fi
  second:
    needs: [first]
    runs-on: ubuntu-24.04
    steps:
      - run: echo unnamed
      - name: Keep
        env:
          NOTE: |
            Not a script either: it's never checked.
        run: |+
          echo keep chomping

YAML
passes "a valid workflow passes, every run block counted" 6

check_workflow release << 'YAML'
jobs:
  release:
    runs-on: ubuntu-24.04
    steps:
      - name: Check the assets
        run: test -s release/notes/release-body.md
      - name: Dry run
        run: |
          echo "Dry run: no release created. A release run would create ${TAG:-the tag's release} (pre-release: $PRERELEASE)" \
            "with this body." | tee -a "$GITHUB_STEP_SUMMARY"
YAML
fails_with "an apostrophe inside a parameter expansion fails, naming the workflow, the job and the step" \
  ": job 'release', step 'Dry run' (run: at line 8) fails bash -n: line 9: unexpected EOF while looking for matching"

# Expressions are replaced before bash sees the block. Unreplaced, the nested quotes of the first block's default end
# the expansion at the expression's first }, leaving an unmatched apostrophe, and the second block's apostrophe would
# fall outside the expansion and hide its bug.
check_workflow expression << 'YAML'
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - name: Expressions
        run: |
          echo "Commit: ${TAG:-${{ github.sha }} "isn't tagged"}"
          if [ "${{ github.event_name }}" = push ] && ${{ inputs.dry_run }}; then
            echo ${{ steps.check.outputs.tag || 'dry-run' }} "${{ format('{0}''s notes', inputs.note) }}"
          fi
YAML
passes "expressions inside a block are tolerated" 1
check_workflow expression-bug << 'YAML'
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - name: Hidden bug
        run: |
          echo "Release: ${TAG:-${{ github.sha }} tag's}"
YAML
fails_with "a bug next to an expression is still found" "job 'build', step 'Hidden bug' (run: at line 6) fails bash -n"

check_workflow third-line << 'YAML'
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - name: First
        run: echo first
      - name: Multi-line
        run: |
          set -euo pipefail
          echo "second line"
          echo "third line" )
          echo "fourth line"
YAML
fails_with "a multi-line block with a syntax error on its third line fails, naming that line" \
  "job 'build', step 'Multi-line' (run: at line 8) fails bash -n: line 11: syntax error near unexpected token"

check_workflow folded << 'YAML'
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - name: Folded
        run: >
          echo one
          if true; then echo two; fi
YAML
fails_with "a folded block is checked as GitHub joins it" "step 'Folded' (run: at line 6) fails bash -n"

check_workflow two << 'YAML'
jobs:
  one:
    runs-on: ubuntu-24.04
    steps:
      - name: Broken
        run: echo "unterminated
  two:
    runs-on: ubuntu-24.04
    steps:
      - uses: actions/checkout@v4
      - run: |
          if true; then
YAML
expect "each failing block gets its own ::error:: line; an unnamed step is named by its number" \
  test "$status" -eq 1 -a -z "$output" -a "$(printf '%s\n' "$errors" | wc -l)" -eq 2 \
  -a "${errors/"$file: job 'one', step 'Broken'"/}" != "$errors" -a "${errors/"$file: job 'two', step '#2'"/}" != "$errors"

good="$work/valid.yml"
run_script "$work/release.yml" "$good"
expect "every file is checked after a failing one" \
  test "$status" -eq 1 -a "$output" = "ok    $good: 6 run blocks pass bash -n" \
  -a "$(printf '%s\n' "$errors" | wc -l)" -eq 1 -a "${errors/"step 'Dry run'"/}" != "$errors"

# Shapes the extractor doesn't read fail loudly instead of being skipped.
step_shape() {
  check_workflow shape << YAML
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - name: Shape
$1
YAML
  fails_with "$2" "$3"
}
step_shape '        run: "echo quoted"' "a quoted run: value fails" "only block scalars and plain one-line values"
step_shape '        run:' "an empty run: value fails" "run: (empty)"
step_shape $'        run: echo one\n          two' "a plain run: value over several lines fails" "a plain run: value over several lines"
step_shape $'        run: |2\n           echo indicator' "an indentation indicator fails" "indentation indicators aren't supported"
step_shape $'        shell: pwsh\n        run: Write-Output x' "a step's non-bash shell fails" "shell 'pwsh'"
step_shape $'        run: |\n            echo deeper\n          echo shallower' "a block line indented less than its first fails" \
  "indented less than its first line"
step_shape $'        run: |\n\n      - run: echo next' "a block scalar with no content fails" "no content"
step_shape '        { run: echo flow }' "a step line that isn't key: value fails" "isn't a key: value pair"
step_shape $'      -\n        run: echo nested' "a step whose keys start on the next line fails" "first key isn't on its - line"
step_shape $'        run: |\n\t  echo tab' "a tab-indented line fails" "indented with a tab"
step_shape $'        run: echo a\n          - b' "a plain run: value continued by a more-indented - line fails" \
  "a plain run: value over several lines"

# Flow-style (inline) jobs and steps fail loudly instead of passing with no run block read.
check_workflow flow-steps << 'YAML'
jobs:
  build:
    runs-on: ubuntu-24.04
    steps: [{run: "echo 'x"}]
YAML
fails_with "a flow sequence on steps: fails" "only a block sequence of steps is supported"
check_workflow flow-steps-next-line << 'YAML'
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      [ {run: "echo 'x"} ]
YAML
fails_with "a flow sequence on the line after steps: fails" "a line under steps: that isn't a - item"
check_workflow flow-job << 'YAML'
jobs:
  build: {runs-on: ubuntu-24.04, steps: [{run: "echo 'x"}]}
YAML
fails_with "a flow mapping job fails" "only a block mapping job is supported"
check_workflow flow-jobs << 'YAML'
jobs: {build: {runs-on: ubuntu-24.04, steps: [{run: "echo 'x"}]}}
YAML
fails_with "a flow mapping on jobs: fails" "only a block mapping of jobs is supported"

# A plain value ends at a comment, as GitHub reads it: this step runs echo "issue, which doesn't parse.
check_workflow comment << 'YAML'
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - name: Issue
        run: echo "issue #5"
YAML
fails_with "a plain run: value is checked without its comment" "step 'Issue' (run: at line 6) fails bash -n"

# Workflow commands need %, CR and LF escaped in the message.
check_workflow percent << 'YAML'
jobs:
  build:
    runs-on: ubuntu-24.04
    steps:
      - name: Coverage 100%
        run: echo "unterminated
YAML
fails_with "a % in the message is escaped as %25" "step 'Coverage 100%25' (run: at line 6)"

check_workflow default-shell << 'YAML'
defaults:
  run:
    shell: pwsh
jobs:
  build:
    runs-on: windows-2025
    steps:
      - run: Write-Output x
YAML
fails_with "a workflow's non-bash default shell fails" "shell 'pwsh'"
printf 'name: No jobs\non: push\n' > "$work/no-jobs.yml"
file="$work/no-jobs.yml"
run_script "$file"
fails_with "a workflow without jobs: fails" "no top-level jobs: key"

file="$work/missing.yml"
run_script "$file"
fails_with "a missing file fails" "can't read the workflow"
run_script
expect "no argument is a usage error" test "$status" -eq 64 -a -z "$output" -a "${errors#usage: }" != "$errors"

if [ "$failures" -ne 0 ]; then
  echo "$failures workflow script check(s) failed."
  exit 1
fi
echo "All workflow script checks passed."
