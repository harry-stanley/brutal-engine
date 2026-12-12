#!/usr/bin/env bash
# Syntax-checks the shell of every step's run: block in the given workflow files with bash -n, so a quoting or syntax
# error fails CI instead of the workflow's own run. release.yml runs only on a tag or a manual dispatch, never from a
# pull request, so nothing else checks its steps before they merge. The tier job runs this over release.yml and ci.yml.
#
# Usage: workflow-scripts-check.sh <workflow.yml>...
# Prints one line per workflow that passes, and one ::error:: line per block that fails, naming the workflow, the job,
# the step and the line. Exit 0: every block parses. Exit 1: a block failed, or a file couldn't be read or has a shape
# the extractor doesn't understand (it fails loudly rather than skip a block). Exit 64: usage.
#
# GitHub replaces each ${{ ... }} expression before bash sees the script, so each is replaced by a placeholder word
# first, in place: quotes around the expression stay as GitHub leaves them. The YAML is read line by line (no PyYAML on
# the runners): run: as literal (|) or folded (>) block scalars, or as a plain one-line value, in the steps of the jobs
# under the top-level jobs: key. Steps with a shell other than bash, flow-style (inline) jobs: and steps, and every
# other YAML shape of a run: value fail. A plain value ends at a comment (whitespace and #), as in YAML.
set -euo pipefail

if [ "$#" -eq 0 ]; then
  echo "usage: $0 <workflow.yml>..." >&2
  exit 64
fi

exec python3 -I - "$@" << 'EOF'
import os, re, subprocess, sys, tempfile

KEY = re.compile(r"([A-Za-z0-9_.-]+|\"[^\"]*\"|'[^']*'):(?:[ \t]+(.*))?$")
BLOCK_HEADER = re.compile(r"([|>])[+-]?(?:[ \t]+#.*)?$")
EXPRESSION = re.compile(r"\$\{\{.*?\}\}")
PLACEHOLDER = "GITHUB_EXPRESSION"


def annotation(text):
    """Text escaped for a workflow command's message: %, CR and LF."""
    return text.replace("%", "%25").replace("\r", "%0D").replace("\n", "%0A")


class Shape(Exception):
    """A YAML shape the extractor doesn't understand, at a 1-based line."""

    def __init__(self, line, message):
        super().__init__(message)
        self.line = line


def unquote(value):
    value = (value or "").strip()
    return value[1:-1] if len(value) >= 2 and value[0] == value[-1] and value[0] in "\"'" else value


def block_scalar(lines, start, parent_indent):
    """The content lines after a block scalar header on line `start` (0-based index of the next line), as
    (text, 1-based line) pairs with the content indentation removed, and the index of the first line after it."""
    content, end = [], start
    while end < len(lines):
        line = lines[end]
        spaces = len(line) - len(line.lstrip(" "))
        if line.strip() and spaces <= parent_indent:
            if line[spaces] == "\t":
                raise Shape(end + 1, "a line indented with a tab")
            break
        content.append((line, end + 1))
        end += 1
    while content and not content[-1][0].strip():
        content.pop()
    if not content:
        raise Shape(start, "a run: block scalar with no content")
    first = next(line for line, _ in content if line.strip())
    indent = len(first) - len(first.lstrip(" "))
    result = []
    for line, number in content:
        if not line.strip():
            result.append(("", number))
        elif len(line) - len(line.lstrip(" ")) < indent:
            raise Shape(number, "a block scalar line indented less than its first line")
        else:
            result.append((line[indent:], number))
    return result, end


def fold(lines):
    """YAML folding (>): adjacent text lines join with a space, a blank line between them is one line break, and
    more-indented lines keep their line breaks."""
    out, blanks, previous_spaced = [], 0, False
    for text, number in lines:
        if not text:
            blanks += 1
            continue
        spaced = text[0] in " \t"
        if out and blanks == 0 and not spaced and not previous_spaced:
            out[-1] = (out[-1][0] + " " + text, out[-1][1])
        else:
            empties = blanks - 1 if out and not spaced and not previous_spaced else blanks
            out.extend(("", number) for _ in range(empties))
            out.append((text, number))
        blanks, previous_spaced = 0, spaced
    return out


def extract(path, text):
    """Every step's run: block of the workflow: (job, step, 1-based run: line, [(script line, workflow line)])."""
    lines = text.split("\n")
    blocks, step = [], None
    in_jobs = has_jobs = False
    job = job_indent = child_indent = steps_indent = item_indent = None
    step_index = 0

    def finish_step():
        nonlocal step
        if step and step["run"]:
            name = step["name"] or f"#{step['index']}"
            blocks.append((job, name, *step["run"]))
        step = None

    index = 0
    while index < len(lines):
        raw = lines[index]
        number = index + 1
        index += 1
        stripped = raw.strip()
        if not stripped or stripped.startswith("#") or (raw == stripped and stripped in ("---", "...")):
            continue
        indent = len(raw) - len(raw.lstrip(" "))
        if raw[indent] == "\t":
            raise Shape(number, "a line indented with a tab")
        body, key_indent, item = raw[indent:], indent, False
        if body == "-" or body.startswith("- "):
            rest = body[1:]
            body = rest.lstrip(" ")
            key_indent, item = indent + 1 + len(rest) - len(body), True
        match = KEY.match(body)
        key = unquote(match.group(1)) if match else None
        value = (match.group(2) or "").strip() if match else body
        is_block = bool(match and value[:1] in ("|", ">"))
        inline = bool(match and value and not value.startswith("#"))
        if is_block:
            if not BLOCK_HEADER.match(value):
                raise Shape(number, f"the block scalar header '{value}' (indentation indicators aren't supported)")
            content, index = block_scalar(lines, index, key_indent)

        if key == "shell" and not re.match(r"bash(\s|$)", value):
            raise Shape(number, f"shell '{value}': only bash run: blocks can be checked")
        if indent == 0:
            finish_step()
            in_jobs = key == "jobs" and not item
            if in_jobs and inline:
                raise Shape(number, f"jobs: {value}: only a block mapping of jobs is supported")
            has_jobs = has_jobs or in_jobs
            job = None
            continue
        if not in_jobs:
            continue
        if job_indent is None:
            job_indent = indent
        if indent == job_indent and not item and key:
            finish_step()
            if inline:
                raise Shape(number, f"job {key}: {value}: only a block mapping job is supported")
            job, child_indent, steps_indent, item_indent, step_index = key, None, None, None, 0
            continue
        if indent <= job_indent or job is None:
            raise Shape(number, "a line under jobs: that isn't a job")
        if child_indent is None:
            child_indent = indent
        if steps_indent is not None and item and (item_indent is None or indent == item_indent) and indent >= steps_indent:
            finish_step()
            if not body:
                raise Shape(number, "a step whose first key isn't on its - line")
            item_indent, step_index = indent, step_index + 1
            step = {"index": step_index, "name": None, "run": None, "key_indent": key_indent}
        elif indent == child_indent and not item:
            finish_step()
            steps_indent = indent if key == "steps" else None
            item_indent = None
            if key == "steps" and inline:
                raise Shape(number, f"steps: {value}: only a block sequence of steps is supported")
            continue
        if steps_indent is not None and not item and (step is None or indent < step["key_indent"]):
            raise Shape(number, f"a line under steps: that isn't a - item: {body}")
        if step is None or key_indent != step["key_indent"]:
            continue
        if not match:
            raise Shape(number, f"a step line that isn't a key: value pair: {body}")
        if key == "name":
            step["name"] = unquote(value)
        elif key == "run":
            if is_block:
                script = fold(content) if value[0] == ">" else content
            elif not (value := re.split(r"(?:^|\s)#", value, maxsplit=1)[0].strip()) or value[0] in "\"'&*![{|>%@`":
                raise Shape(number, f"run: {value or '(empty)'}: only block scalars and plain one-line values are supported")
            else:
                following = next((l for l in lines[index:] if l.strip() and not l.strip().startswith("#")), "")
                if len(following) - len(following.lstrip(" ")) > key_indent:
                    raise Shape(number, "a plain run: value over several lines: use a block scalar (| or >)")
                script = [(value, number)]
            step["run"] = (number, script)
    finish_step()
    if not has_jobs:
        raise Shape(1, "no top-level jobs: key")
    return blocks


def check(path, scratch):
    """Prints the result for one workflow; returns the number of failures."""
    try:
        with open(path, encoding="utf-8") as file:
            text = file.read()
    except (OSError, UnicodeDecodeError) as error:
        message = f"{path}: can't read the workflow: {error}"
        print(f"::error::{annotation(message)}", file=sys.stderr)
        return 1
    try:
        blocks = extract(path, text)
    except Shape as error:
        message = f"{path}:{error.line}: {error} (workflow-scripts-check.sh can't read this shape)"
        print(f"::error::{annotation(message)}", file=sys.stderr)
        return 1
    failures = 0
    for job, step, run_line, script in blocks:
        file_name = os.path.join(scratch, "run.sh")
        with open(file_name, "w", encoding="utf-8") as file:
            file.write("\n".join(EXPRESSION.sub(PLACEHOLDER, line) for line, _ in script) + "\n")
        result = subprocess.run(["bash", "-n", file_name], capture_output=True, text=True)
        if result.returncode == 0:
            continue
        failures += 1
        messages = []
        for message in result.stderr.splitlines():
            located = re.match(re.escape(file_name) + r": line (\d+): (.*)$", message)
            if located and 1 <= int(located.group(1)) <= len(script):
                messages.append(f"line {script[int(located.group(1)) - 1][1]}: {located.group(2)}")
            else:
                messages.append(message.replace(file_name + ": ", "block ").replace(file_name, "block"))
        detail = "; ".join(messages) or f"exit {result.returncode}"
        message = f"{path}: job '{job}', step '{step}' (run: at line {run_line}) fails bash -n: {detail}"
        print(f"::error::{annotation(message)}", file=sys.stderr)
    if failures == 0:
        print(f"ok    {path}: {len(blocks)} run blocks pass bash -n")
    return failures


with tempfile.TemporaryDirectory() as scratch:
    total = sum(check(path, scratch) for path in sys.argv[1:])
sys.exit(1 if total else 0)
EOF
