"""Before a heavy command, ask Parley whether this machine has memory for it.

A build, a test run, a container or a sub-agent can take gigabytes. Several agents that each start one, with nobody counting, ran
a machine out of memory and took the broker down with it. So before one starts, this asks `parley room`, which asks this
machine's one queue. When memory is short the command is refused with the reason, and Parley gives the agent a turn once there
is room. Work that already runs is never touched.

**What is heavy is decided here, by name, before anything is asked**, so reading, editing, git and every other command cost only
this script's own start. A command this does not know runs: holding ordinary work by mistake is worse than missing a build.

**It never stops work because it failed.** No agent here, no `parley`, a broker that does not answer, an answer it cannot read:
it prints nothing and the command runs.
"""

from __future__ import annotations

import json
import os
import re
import subprocess
import sys
import time
from pathlib import Path

TIMEOUT = 4

# What `parley` ends with when it does not know an option.
REFUSED_OPTION = 64

SHELLS = frozenset({"Bash", "PowerShell"})
SUBAGENTS = frozenset({"Agent", "Task"})

# Where one command ends and the next begins. A line that ends in a backslash goes on.
SPLIT = re.compile(r"&&|\|\||[;&|\n(){}]")
# Words that start a program without being it: `CI=1 npm test`, `timeout 60 dotnet test`.
ASSIGNED = re.compile(r"[A-Za-z_]\w*=")
LEAD = frozenset({"sudo", "time", "nohup", "exec", "call", "start", "env", "command", "xargs", "then", "do", "else", "if", "while", "!"})
LEAD_WITH_VALUE = frozenset({"timeout", "nice"})
RUNNERS = frozenset({"npx", "pnpx", "bunx"})
ALWAYS = frozenset(
    "msbuild jest vitest playwright cypress tsc webpack pytest tox nox mvn mvnw gradle gradlew sbt bazel make ninja".split()
)
JS = frozenset("test build ci install i add e2e typecheck lint".split())
CONTAINERS = frozenset("build run up start buildx".split())
SUBCOMMANDS = {
    "dotnet": frozenset("build test run publish pack msbuild watch".split()),
    "npm": JS, "pnpm": JS, "yarn": JS, "bun": JS,
    "cargo": frozenset("build test run bench check clippy install".split()),
    "go": frozenset("build test install run".split()),
    "docker": CONTAINERS, "podman": CONTAINERS, "docker-compose": CONTAINERS, "podman-compose": CONTAINERS,
}
# An option of a word in LEAD that takes the next word as its value: `env -u CI make`, `sudo -u ci make`, `xargs -n 1 make`.
VALUED = {"env": {"-u", "-C"}, "sudo": {"-u", "-g"}, "xargs": {"-n", "-P", "-I", "-L", "-a", "-d"}, "exec": {"-a"},
          "uv": {"--with", "-p", "--python", "--extra", "--group", "--package", "--directory", "--project"}}
# A program or script of tests by its own name: `Orders.Tests.exe`, `run-tests.ps1`, and never `latest.ps1`.
TESTS = re.compile(r"((^|[\\/_.-])(run)?[Tt]ests?|Tests?)\.(exe|ps1)$")
# What `python -m` and `uv run -m` start that takes a lot of memory.
MODULES = frozenset({"pytest", "unittest", "tox"})
# What takes its memory outside the agent's own processes, or in the agent itself, so that nothing measured there would be true.
UNMEASURED = frozenset({"sub-agent", "docker", "podman", "docker-compose", "podman-compose"})
# Skipped before the word that says what the program is asked to do.
BETWEEN = frozenset({"run", "compose"})
# A command longer than this is looked at only this far: the check must cost nothing beside the command.
LOOKED_AT = 20_000
# How a here-document names the line that ends it. `<<<` is not one.
HERE = re.compile(r"<<-?[ \t]*(['\"]?)([\w.-]+)\1")
IN_ONE_WORD = str.maketrans({c: "_" for c in "&|;(){}\n\r\t #"})


def commands_only(text: str) -> str:
    """The text with every quoted string made one word, and with comments, here-documents and `${names}` left out.

    A commit message may well say "dotnet build", and a program may well be quoted. Goes over the text once, whatever is in it:
    a mark that is never closed is an ordinary character, and is looked for once.
    """
    out: list[str] = []
    ends: list[str] = []
    unclosed: set[str] = set()
    at, size = 0, len(text)

    def close(mark: str, start: int) -> int:
        if mark in unclosed:
            return -1
        found = text.find(mark, start)
        while mark == '"' and found > 0:
            back = found
            while back > start and text[back - 1] == "\\":
                back -= 1
            if (found - back) % 2 == 0:
                break
            found = text.find(mark, found + 1)
        if found < 0:
            unclosed.add(mark)
        return found

    while at < size:
        c = text[at]

        # PowerShell's here-string: @' to a line that starts with '@.
        if c == "@" and text[at + 1 : at + 2] in ("'", '"'):
            mark = "\n" + text[at + 1] + "@"
            found = close(mark, at + 2)
            if found >= 0:
                out.append("_")
                at = found + 3
                continue
        elif c in "'\"":
            found = close(c, at + 1)
            if found >= 0:
                out.append(text[at + 1 : found].translate(IN_ONE_WORD) or "_")
                at = found + 1
                continue
        elif text.startswith("${", at):
            found = close("}", at + 2)
            if found >= 0:
                out.append("_")
                at = found + 1
                continue
        elif c == "#" and (at == 0 or text[at - 1].isspace() or text[at - 1] == ";"):
            found = text.find("\n", at)
            at = size if found < 0 else found
            continue
        elif text.startswith("<<<", at):
            out.append(" ")
            at += 3
            continue
        elif c == "<" and (here := HERE.match(text, at)):
            ends.append(here.group(2))
            at = here.end()
            continue
        elif c == "\n" and ends:
            for end in ends:
                while at < size:
                    line = text.find("\n", at + 1)
                    line = size if line < 0 else line
                    was, at = text[at + 1 : line].strip(), line
                    if was == end:
                        break
            ends.clear()
            out.append("\n")
            at += 0 if at >= size else 1
            continue

        out.append(c)
        at += 1

    return "".join(out)


def program(word: str) -> str:
    """A program's own name, without its folder or Windows ending."""
    name = re.split(r"[\\/]", word)[-1].lower()

    return re.sub(r"\.(exe|cmd|bat)$", "", name)


def heavy_kind(words: list[str]) -> str:
    """What kind of heavy program one simple command starts, or nothing. Goes over its words once.

    Made of this script's own words and never of the command's: what comes out is kept on disk, and a command may hold a password.
    """
    at = 0

    while at < len(words):
        word = program(words[at])

        if ASSIGNED.match(words[at]):
            at += 1
        elif words[at].startswith("$") and words[at + 1 : at + 2] == ["="]:
            at += 2
        elif word in LEAD:
            at += 1
            # `command -v make` asks where a program is, and starts none.
            if word == "command" and words[at : at + 1] in (["-v"], ["-V"]):
                return ""
            while at < len(words) and words[at].startswith("-"):
                at += 2 if words[at] in VALUED.get(word, ()) else 1
        elif (word in ("uv", "poetry")) and words[at + 1 : at + 2] == ["run"]:
            at += 2
            while at < len(words) and words[at].startswith("-"):
                if words[at] in ("-m", "--module"):
                    return words[at + 1] if words[at + 1 : at + 2] and words[at + 1] in MODULES else ""
                at += 2 if words[at] in VALUED["uv"] else 1
        elif word in LEAD_WITH_VALUE:
            at += 1
            while at < len(words) and (words[at].startswith("-") or words[at][0].isdigit() or words[at].isupper()):
                at += 1
        else:
            break
    else:
        return ""

    name, rest = program(words[at]), [word.lower() for word in words[at + 1 :]]

    if "--version" in rest or "--help" in rest or rest[:1] in (["-v"], ["-h"]):
        return ""

    if name in ALWAYS:
        return name

    if name == "yarn" and not rest:
        return "yarn install"

    if TESTS.search(words[at]):
        return "tests"

    if name in RUNNERS:
        return next((word for word in rest if word in ALWAYS or word in ("next", "vite")), "")

    if name in SUBCOMMANDS:
        asks = SUBCOMMANDS[name]
        # Options before it may have values, which cannot be told from it: `docker compose -f a.yml up`.
        option = False
        for word in rest[:8]:
            if word.split(":")[0] in asks:
                return f"{name} {word.split(':')[0]}"
            if not word.startswith("-") and not option and word not in BETWEEN:
                return ""
            option = word.startswith("-")
        return ""

    if name == "cmake":
        return "cmake build" if "--build" in rest else ""

    if re.fullmatch(r"python[\d.]*|py", name):
        return rest[1] if rest[:1] == ["-m"] and rest[1:2] and rest[1] in MODULES else ""

    if name in ("pwsh", "powershell"):
        # The words after -Command are a program of their own, in one word when quoted: only one that starts with the script runs it.
        given = [("_" not in re.split(r"[\\/]", word.lstrip("_"))[0] or before not in ("-c", "-command"), word)
                 for before, word in zip([""] + rest, words[at + 1 :])]
        return "tests" if any(runs and TESTS.search(word) for runs, word in given) else ""

    return ""


def kind_of(tool: str, given: dict) -> str:
    """What kind of thing that takes a lot of memory a tool call starts, or nothing."""
    if tool in SUBAGENTS:
        return "sub-agent"

    command = given.get("command") if tool in SHELLS else None

    if not isinstance(command, str):
        return ""

    kinds = (heavy_kind(part.split()) for part in SPLIT.split(commands_only(command[:LOOKED_AT].replace("\\\n", " "))))

    # Each once, in the order they come: `dotnet build && dotnet test` is a kind of its own.
    return " + ".join(list(dict.fromkeys(kind for kind in kinds if kind))[:3])


def reason(woken: bool, free: int, needs: int, helper: bool) -> str:
    """What the agent is told."""
    amounts = f"{free / 2**30:.1f} GB is left for new work and it needs {needs / 2**30:.1f} GB"

    if helper:
        then = "You are a sub-agent, so finish now and say that this command was held for memory; whoever started you will run it later."
    elif woken:
        then = (
            "Do not retry it in a loop and do not look for another way to run it. Do other work that needs no build or test, or say "
            "in one line what waits and end your turn: Parley gives you a turn when there is room."
        )
    else:
        then = (
            "Do not look for another way to run it. Do other work that needs no build or test, and try it again in a few minutes. "
            "The person can let it run now with Start anyway in Parley."
        )

    return f"Parley: this machine is short of memory, so this has not started. {amounts}. {then}"


def main() -> int:
    payload = json.loads(sys.stdin.read() or "{}")

    if not isinstance(payload, dict) or payload.get("hook_event_name") != "PreToolUse":
        return 0

    given = payload.get("tool_input")

    kind = kind_of(payload.get("tool_name") or "", given if isinstance(given, dict) else {})

    if not kind:
        return 0

    from parley_waiting import enrolled, the_tool

    folder = enrolled(Path(payload.get("cwd") or os.getcwd()))
    tool = the_tool(folder) if folder is not None else None

    if tool is None:
        return 0

    # One budget, however many times it is asked, so a retry never takes the hook past its own timeout in hooks.json.
    deadline = time.monotonic() + TIMEOUT

    def ask(*more: str) -> subprocess.CompletedProcess:
        left = deadline - time.monotonic()

        if left <= 0:
            raise TimeoutError

        return subprocess.run([tool, "room", *more], capture_output=True, text=True, timeout=left, check=False, cwd=str(folder))

    # A sub-agent must not take the place kept for its agent. A tool older than these flags refuses them, and is asked as before.
    helper = bool(payload.get("agent_id"))
    who = ["--sub-agent"] if helper else []
    asked = ask(*who, *(["--kind", kind] if UNMEASURED.isdisjoint(kind.split()) else []))
    if asked.returncode == REFUSED_OPTION and helper:
        asked = ask(*who)
    if asked.returncode == REFUSED_OPTION:
        asked = ask()

    words = asked.stdout.split()

    if asked.returncode != 0 or len(words) != 4 or words[0] != "held":
        return 0

    print(
        json.dumps(
            {
                "hookSpecificOutput": {
                    "hookEventName": "PreToolUse",
                    "permissionDecision": "deny",
                    "permissionDecisionReason": reason(words[1] == "1", int(words[2]), int(words[3]), helper),
                }
            }
        )
    )

    return 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except Exception:  # noqa: BLE001 - never stops work because it failed; see above
        sys.exit(0)
