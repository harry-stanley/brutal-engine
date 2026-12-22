#!/usr/bin/env bash
# Writes a release's SHA256SUMS: one line per asset, in the format sha256sum --check reads
# (docs/06-ci-cd-and-release.md, "release.yml"). release.yml runs it, and release-checksums-test.sh is its self-test.
#
# Usage: release-checksums.sh <output file> <file>...
#
# A line is what sha256sum prints in the file's own folder: the lower-case hash, two spaces and the bare name, because
# the assets of a release are downloaded into one folder. The lines are sorted by name, by byte value.
# Fails with exit 1 and one ::error:: line on stderr when no file is given; when a file is missing, unreadable or empty,
# is named - (which sha256sum reads as standard input), or is the output file or has its name; when two files have the
# same name; when sort or sha256sum fails; and when the output file can't be written. A run that succeeds replaces an
# existing output file. Every check and hash comes before the write, so a run that fails at one of them leaves that file
# as it was; a write that fails can leave it cut short. No argument at all exits 64.
set -euo pipefail

fail() {
  echo "::error::release-checksums: $*" >&2
  exit 1
}

if [ $# -eq 0 ]; then
  echo "usage: release-checksums.sh <output file> <file>..." >&2
  exit 64
fi
output=$1
shift
if [ $# -eq 0 ]; then
  fail "no file to list in $output."
fi

declare -A paths=()
for path in "$@"; do
  name=${path##*/}
  if [ ! -f "$path" ] || [ ! -r "$path" ]; then
    fail "$path doesn't exist or isn't a readable file."
  elif [ ! -s "$path" ]; then
    fail "$path is empty."
  elif [ "$name" = - ]; then
    fail "$path can't be listed: sha256sum reads the name - as standard input."
  elif [ "$name" = "${output##*/}" ] || [ "$path" -ef "$output" ]; then
    fail "$path is the output file $output or has its name."
  elif [ -n "${paths[$name]:-}" ]; then
    fail "${paths[$name]} and $path have the same name."
  fi
  paths[$name]=$path
done

mapfile -d '' -t names < <(printf '%s\0' "${!paths[@]}" | LC_ALL=C sort -z)
lines=()
for name in "${names[@]}"; do
  path=${paths[$name]}
  folder=${path%"$name"}
  line=$(env -C "${folder:-.}" sha256sum -- "$name") || fail "can't hash $path."
  lines+=("$line")
done
# A process substitution hides its exit status: a sort that failed shows only in the names it didn't give.
[ "${#lines[@]}" -eq $# ] || fail "can't sort the names."
{ printf '%s\n' "${lines[@]}" > "$output"; } 2> /dev/null || fail "can't write $output."
