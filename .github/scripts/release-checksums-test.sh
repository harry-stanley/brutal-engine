#!/usr/bin/env bash
# Self-test for release-checksums.sh. The tier job runs it, and release.yml runs it before the script lists a release's
# assets, so a broken script fails loudly instead of publishing wrong checksums. Each case makes files in a scratch
# folder and checks the script's exit code, its messages and its SHA256SUMS, which sha256sum --check then reads in a
# flat copy of the files, as a downloader would. A "skip" line names rows this machine can't run.
set -euo pipefail

script="$(cd "$(dirname "$0")" && pwd)/release-checksums.sh"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
failures=0
case_number=0

# Two texts and their SHA-256 hashes from FIPS 180-2, appendix B.
readonly TEXT_1=abc
readonly HASH_1=ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad
readonly TEXT_2=abcdbcdecdefdefgefghfghighijhijkijkljklmklmnlmnomnopnopq
readonly HASH_2=248d6a61d20638b8e5c026930c3e6039a33ce45964ff2167f6ecedd419db06c1

# Starts a case in an empty folder of its own, the current folder from then on.
fresh() {
  mkdir "$work/case$((++case_number))"
  cd "$work/case$case_number"
}

# file <path> <text>: makes a file of exactly <text>, and its folder.
file() {
  mkdir -p -- "$(dirname -- "$1")"
  printf '%s' "$2" > "$1"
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
    echo "      exit $status; stdout: $output"
    echo "      stderr: $errors"
    echo "      SHA256SUMS:"
    if [ -f SHA256SUMS ]; then
      sed 's/^/        /' SHA256SUMS
    fi
    failures=$((failures + 1))
  fi
}

# skip <text>: names rows that don't run here, and why. They count neither as ok nor as failed.
skip() {
  echo "skip  $1"
}

# wrote <line>...: the last run succeeded without a message, and SHA256SUMS holds exactly these lines.
wrote() {
  [ "$status" -eq 0 ] && [ -z "$output$errors" ] && printf '%s\n' "$@" | cmp -s - SHA256SUMS
}

# passes_flat <file>...: sha256sum --check passes in a folder that holds copies of the files and of SHA256SUMS.
passes_flat() {
  mkdir flat && cp -- "$@" SHA256SUMS flat && (cd flat && sha256sum --check --strict SHA256SUMS > /dev/null 2>&1)
}

# changed_byte_fails <name>: in passes_flat's folder, the check fails for <name>, and only for it, once one byte of it
# has changed.
changed_byte_fails() {
  (cd flat && printf 'X' | dd of="$1" bs=1 seek=1 conv=notrunc status=none \
    && ! LC_ALL=C sha256sum --check --strict SHA256SUMS > "$work/check" 2> /dev/null) \
    && [ "$(grep -v ': OK$' "$work/check")" = "$1: FAILED" ]
}

# failed <text>: the last run exited 1, with nothing on stdout and one line on stderr, an ::error:: line with <text>.
failed() {
  [ "$status" -eq 1 ] && [ -z "$output" ] && [ "$(wc -l < "$work/stderr")" -eq 1 ] \
    && [[ $errors == "::error::release-checksums: "*"$1"* ]]
}

# refused <text>: the last run failed, and left no SHA256SUMS.
refused() {
  failed "$1" && [ ! -e SHA256SUMS ]
}

# kept <text>: the last run failed, and the SHA256SUMS that was there still says "old".
kept() {
  failed "$1" && [ "$(cat SHA256SUMS)" = old ]
}

# Files in folders of their own. By byte value Z comes before a; in most languages' order it comes after b, so the case
# also runs in such a locale where there is one.
collating=$(grep -Eim1 '^en_(US|GB)\.utf-?8$' < <(locale -a 2> /dev/null) || true)
if [ -z "$collating" ]; then
  skip "files in different folders, in a language's locale: no en_US or en_GB UTF-8 locale is installed"
fi
for locale in C ${collating:+"$collating"}; do
  fresh
  file linux/b.zip "$TEXT_1"
  file windows/a.zip "$TEXT_2"
  file notes/Z.md "$TEXT_1"
  LC_ALL=$locale run_script SHA256SUMS linux/b.zip windows/a.zip notes/Z.md
  expect "files in different folders are listed by bare name, sorted by byte value (LC_ALL=$locale)" \
    wrote "$HASH_1  Z.md" "$HASH_2  a.zip" "$HASH_1  b.zip"
  expect "sha256sum --check --strict passes in a flat copy (LC_ALL=$locale)" \
    passes_flat linux/b.zip windows/a.zip notes/Z.md
  expect "one changed byte fails the check, for that file only (LC_ALL=$locale)" changed_byte_fails b.zip
done

# Names that need care.
fresh
file "a folder/a b.zip" "$TEXT_1"
run_script SHA256SUMS "a folder/a b.zip"
expect "a name with a space is written as it is" wrote "$HASH_1  a b.zip"
expect "a name with a space passes the check" passes_flat "a folder/a b.zip"
fresh
file -b.zip "$TEXT_1"
run_script SHA256SUMS -b.zip
expect "a name with a leading dash is a file, not an option" wrote "$HASH_1  -b.zip"
expect "a name with a leading dash passes the check" passes_flat -b.zip
fresh
file folder/- "$TEXT_1"
run_script SHA256SUMS folder/-
expect "a file named - is refused" refused "folder/- can't be listed"

# Refusals. The bad file comes after a good one.
fresh
run_script SHA256SUMS
expect "no file is refused" refused "no file to list in SHA256SUMS"
fresh
file a.zip "$TEXT_1"
run_script SHA256SUMS a.zip folder/b.zip
expect "a missing file is refused" refused "folder/b.zip doesn't exist"
mkdir folder
run_script SHA256SUMS a.zip folder
expect "a folder is refused" refused "folder doesn't exist or isn't a readable file"
file folder/b.zip ""
run_script SHA256SUMS a.zip folder/b.zip
expect "an empty file is refused" refused "folder/b.zip is empty"
if [ "$(id -u)" -eq 0 ]; then
  skip "an unreadable file is refused: root can read every file"
else
  file folder/c.zip "$TEXT_1"
  chmod a-r folder/c.zip
  run_script SHA256SUMS a.zip folder/c.zip
  expect "an unreadable file is refused" refused "folder/c.zip doesn't exist or isn't a readable file"
fi
file folder/a.zip "$TEXT_2"
run_script SHA256SUMS a.zip folder/a.zip
expect "two files of the same name are refused" refused "a.zip and folder/a.zip have the same name"

# The output file: replaced by a run that succeeds, kept by one that fails, and never one of the files.
fresh
file a.zip "$TEXT_1"
file SHA256SUMS $'old\n'
run_script SHA256SUMS a.zip b.zip
expect "a run that fails keeps an existing output file" kept "b.zip doesn't exist"
run_script SHA256SUMS a.zip SHA256SUMS
expect "the output file is refused as an input, and keeps its content" kept "SHA256SUMS is the output file"
run_script SHA256SUMS a.zip
expect "a run that succeeds replaces an existing output file" wrote "$HASH_1  a.zip"
fresh
file folder/SHA256SUMS "$TEXT_1"
run_script SHA256SUMS folder/SHA256SUMS
expect "a file with the output file's name is refused" refused "folder/SHA256SUMS is the output file SHA256SUMS or has its name"
fresh
file a.zip $'old\n'
ln a.zip SHA256SUMS
run_script SHA256SUMS a.zip
expect "a file that is the output file under another name is refused" kept "a.zip is the output file SHA256SUMS"
fresh
file a.zip "$TEXT_1"
run_script folder/SHA256SUMS a.zip
expect "an output file that can't be written fails" refused "can't write folder/SHA256SUMS"
run_script
expect "no argument is a usage error" test "$status" -eq 64 -a -z "$output"

# A tool that fails inside the script: a fake one in PATH, which prints nothing and exits 2.
for fake in "sort:can't sort the names" "sha256sum:can't hash a.zip"; do
  tool=${fake%%:*}
  fresh
  file a.zip "$TEXT_1"
  file "fake/$tool" $'#!/bin/sh\nexit 2\n'
  chmod +x "fake/$tool"
  PATH=$PWD/fake:$PATH run_script SHA256SUMS a.zip
  expect "a $tool that fails is a failed run" refused "${fake#*:}"
done

if [ "$failures" -ne 0 ]; then
  echo "$failures release checksums check(s) failed."
  exit 1
fi
echo "All release checksums checks passed."
