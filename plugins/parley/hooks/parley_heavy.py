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
import shutil
import subprocess
import sys
from pathlib import Path

TIMEOUT = 4

SHELLS = frozenset({"Bash", "PowerShell"})
SUBAGENTS = frozenset({"Agent", "Task"})

# Words that start a program without being it: `timeout 60 dotnet test`, `CI=1 npm test`, `& "x.exe"`.
LEAD = (
    r"(?:(?:[A-Za-z_]\w*=\S*|sudo|time|nohup|exec|call|start|env|command|&|\(|\{|then|do|else|timeout(?:\s+-\S+)*\s+\S+|nice(?:\s+-n\s*\S+)?)\s*)*"
)
HEAVY = re.compile(
    r"(?:^|[;&|\n(])\s*" + LEAD + r"(?:\S*[\\/])?(?:"
    r"dotnet(?:\.exe)?\s+(?:build|test|run|publish|pack|msbuild|watch)"
    r"|msbuild(?:\.exe)?"
    r"|(?:npm|pnpm|yarn|bun)(?:\.cmd)?\s+(?:run\s+)?(?:test|build|ci|install|e2e|typecheck|lint)"
    r"|(?:npx|pnpx|bunx)\s+(?:\S+\s+)*?(?:jest|vitest|playwright|cypress|tsc|webpack|next|vite)"
    r"|jest|vitest|playwright|cypress|tsc|webpack"
    r"|pytest|tox|nox"
    r"|python[\d.]*\s+-m\s+(?:pytest|unittest|tox)"
    r"|cargo\s+(?:build|test|run|bench|check|clippy|install)"
    r"|go\s+(?:build|test|install)"
    r"|(?:mvnw?|gradlew?|sbt|bazel)(?:\.bat|\.cmd)?"
    r"|make|ninja|cmake\s+--build"
    r"|(?:docker|podman)\s+(?:compose\s+)?(?:build|run|up|start|buildx)"
    r"|(?:docker|podman)-compose\s+(?:build|run|up|start)"
    r"|(?:pwsh|powershell)(?:\.exe)?\s+(?:-\S+\s+)*\S*test\S*\.ps1"
    r"|\S*[Tt]ests?\.exe"
    r")(?=$|[\s;&|)])"
)
# Words in quotes, and here-documents, are text and not commands: a commit message may well say "dotnet build".
QUOTED = re.compile(r"<<-?\s*(['\"]?)(\w+)\1.*?^\s*\2\s*$|'[^']*'|\"(?:\\.|[^\"\\])*\"", re.DOTALL | re.MULTILINE)


def is_heavy(tool: str, given: dict) -> bool:
    """Whether a tool call starts something that takes a lot of memory."""
    if tool in SUBAGENTS:
        return True

    command = given.get("command") if tool in SHELLS else None

    return isinstance(command, str) and HEAVY.search(QUOTED.sub("''", command)) is not None


def reason(woken: bool, free: int, needs: int, helper: bool) -> str:
    """What the agent is told."""
    amounts = f"{free / 2**30:.1f} GB is free and it needs {needs / 2**30:.1f} GB"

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

    if not is_heavy(payload.get("tool_name") or "", given if isinstance(given, dict) else {}):
        return 0

    from parley_waiting import enrolled

    folder = enrolled(Path(payload.get("cwd") or os.getcwd()))
    tool = shutil.which("parley")

    if folder is None or tool is None:
        return 0

    asked = subprocess.run([tool, "room"], capture_output=True, text=True, timeout=TIMEOUT, check=False, cwd=str(folder))
    words = asked.stdout.split()

    if asked.returncode != 0 or len(words) != 4 or words[0] != "held":
        return 0

    print(
        json.dumps(
            {
                "hookSpecificOutput": {
                    "hookEventName": "PreToolUse",
                    "permissionDecision": "deny",
                    "permissionDecisionReason": reason(words[1] == "1", int(words[2]), int(words[3]), bool(payload.get("agent_id"))),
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
