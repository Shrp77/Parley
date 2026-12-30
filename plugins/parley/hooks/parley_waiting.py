"""Tell an attended session when Parley mail is waiting for it, and when it is about to stop owing work.

Why this exists
---------------
Parley's inbox is pull: an agent collects its messages by calling ``parley_inbox``,
and it can only call anything when its session takes a turn. That is fine for an
agent the supervisor starts -- it is given a turn precisely because something is
waiting. It is not fine for the case nobody designed for, which is also the
common one: a repository a person has open.

Such a session reports ``live`` and never looks. A message can sit in it for
hours while every indicator says the deployment is healthy. The standing
instructions say to call ``parley_inbox`` when work starts, but that is a rule
nothing enforces.

Where it runs, and why each one
-------------------------------
Four events, in two pairs, because an agent can be deaf in two different ways.

``SessionStart`` and ``UserPromptSubmit`` catch the turn boundary a person
drives. They are not enough on their own: they only fire when a human types, so
an agent working through a long turn learns nothing until that turn is over.

``PostToolBatch`` fires once after every tool call in a batch resolves, *before
the next model request*. That is genuine mid-turn delivery -- an answer arriving
while the agent is still working reaches it during that work rather than on some
later prompt.

``Stop`` fires when the agent finishes responding, and is the interlock. Feedback
returned here continues the conversation so the model can act on it, which turns
"remember to check your mail" from a standing instruction into something an agent
cannot walk past: it may not go idle carrying uncollected mail. That does not
rescue a session already parked at an empty prompt -- nothing can, since a parked
session runs no code -- but it stops one entering that state with mail waiting.

Work owed
---------
It also asks how many open exchanges wait on this agent's next word
(``--with-owed``), and tells it only at ``Stop``. The broker counts every one,
leaving out only an exchange whose message is still uncollected (that is mail),
the facilitator's question, and one in a conversation where the agent is waiting
on an agent a person has stopped. It does not try to tell an agent rightly waiting
on somebody else's answer from one that stopped half way: which owed exchange a
request is for is recorded nowhere, and every rule that tried went quiet on real
work in some case. So a waiting agent is told too, and says so in one line and
finishes. Nothing gives an agent another turn until something new arrives, so one
that answered the newest message and stopped with work left leaves it there
until a person notices, and a session a person opened reports no turns at all.
Held once, like mail, and told the ways out: answer, report blocked, ask whoever
can give what it needs, or say it is waiting. None of them is a Clarify that only
says "pausing": that would hand the next word to a requester who was asked
nothing, whose own hook would hand it straight back.

The cost recurs: unlike mail, which collecting clears, an exchange stays owed
until it is answered, so every ``Stop`` while it is owed costs one more model
turn.

Why the event comes from the payload
------------------------------------
Every hook payload carries ``hook_event_name``, so the shape of the output is
decided from that rather than from an argument in ``hooks.json``. An argument
would be a second copy of a fact the runtime already states, and two copies of a
fact disagree eventually: a mistyped mode would be invisible, because this script
swallows its own failures by design and would simply go quiet. Reading the
payload also means adding an event is one edit rather than two that must match.

An event this script does not recognise produces silence. Printing the wrong
shape is worse than printing nothing -- plain text on ``PostToolBatch`` is a
parse failure rather than a notice -- and silence is what every other failure
here already does.

What it deliberately does not do
--------------------------------
**It never prints a message's contents.** Not the payload, not the subject, not
the sender's words. SPEC.md 13 requires a peer's words to arrive wrapped in the
envelope that marks them as data rather than instruction, and ``parley_inbox``
is what applies that wrapping. Text injected by a hook arrives with no envelope
at all, in a channel the model has every reason to trust, which is precisely the
injection route the envelope exists to close. Counts are safe because a number
cannot carry an instruction. The agent still has to go and collect.

That rule is why the model-facing events use ``additionalContext`` and not
``systemMessage``. They are not two spellings of the same thing: ``systemMessage``
is shown to the person, ``additionalContext`` is delivered to the model. Using the
wrong one fails in whichever direction is silent -- a notice the model never sees,
or peer-adjacent text on a screen -- and both look like the hook working.

**It stays out of subagents.** A payload carrying ``agent_id`` is a subagent, and
collecting is destructive: the broker stamps ``delivered_utc`` as it hands a
message over, so whoever calls ``parley_inbox`` consumes it. A subagent that
collected would read the mail into a context that ends with the subagent, mark it
delivered, and leave the principal none the wiser and the notice permanently
silent. That converts unread mail into destroyed mail, which is worse than the
failure this file exists to fix. ``SubagentStop`` and ``TeammateIdle`` are not
wired for the same reason.

**It holds a turn from ending at most once.** ``Stop`` payloads carry
``stop_hook_active``, true when the turn is already continuing because a stop
hook asked it to. Returning feedback again on that pass is how a session
livelocks -- an agent that declines to collect would be handed the same notice
for ever -- so the second pass is silent and the turn ends. The runtime keeps its
own backstop at eight consecutive blocks, but arriving there means eight wasted
model turns and a warning; this never gets close, and a livelocked session is a
far worse outcome than a missed message.

The bound is one extra turn *per turn*, not one in total, and the same is true
of ``PostToolBatch``: while something stays uncollected the notice repeats on
every batch and at the end of every turn. Collecting stops it, because the
broker stamps ``delivered_utc`` as it hands the message over. What does not stop
it is a repository where collecting is impossible -- a ``.mcp.json`` and a
reachable broker are enough to make this file speak, and the Parley server
failing to start is not something it can see. There the notice recurs for ever, which is
loud, and deliberately so: it is the same trade SPEC.md 11.1 records for the
supervisor, where one wasted turn per new message is accepted because the
alternative is losing the message silently. A deployment that cannot collect
its mail is broken, and being told so on every turn is better than hours of
quiet.

File gone notices
-----------------
A notice that a file this agent fetched has gone, or that one it fetched or placed
went missing or was tampered with on disk by something other than Parley, is counted with the mail, and like the mail it is only a count: never the file's name, which
its placer chose and which is as much a peer's words as a payload is. A notice
wakes nothing -- it waits for the next inbox check -- and holding a turn open
at ``Stop`` is asking for a turn, so there notices are mentioned only beside
mail that holds the turn anyway.

The count is asked for with ``--with-files``.

What it costs
-------------
Two things, both measured rather than estimated, and recorded here because §14's
habit is to write a cost down rather than argue it away.

One extra model turn per turn, not one in total, and the same repetition on
``PostToolBatch``: while something stays uncollected the notice returns on every
batch and at the end of every turn.

And about 150 ms of wall clock per invocation -- interpreter start, then one
``parley waiting`` -- which now lands after every tool batch rather than only at
a turn boundary. A turn with twenty batches pays roughly three seconds. That is
the price of mid-turn delivery and it is worth paying, but it is not free, and a
future maintainer wondering why turns feel slower in a Parley repository should
find the answer here rather than have to measure it again.

One question, however many projects. A repository's ``.mcp.json`` says only
which agent it is; what the agent is called and which projects it is in are this
machine's, in its Agents registry. So the hook does not read the agent from the
file, and never reads the registry: it asks ``parley waiting`` with no agent,
from the repository, and the tool finds the agent the way its adapter does,
asks every project's broker at once, each within a few seconds, and prints the
counts added together. A project slow to answer is dropped there and the others
are still counted. ``TIMEOUT`` bounds the whole question, a retry included.
A file with no ``parleyAgentId`` is not asked about at all, so a repository that
has never heard of Parley costs no process.

It also stays silent when nothing is waiting. A hook that speaks on every turn
is one people learn to ignore, and this needs to be worth reading on the rare
turn it appears.

And it fails silently. Any error at all -- no database, no configuration,
malformed JSON, a schema this build has never seen -- exits zero with no output.
A session that cannot be worked in because its mail-check threw is a worse
outcome than one that does not know it has mail.
"""

from __future__ import annotations

import json
import os
import shutil
import subprocess
import sys
import time
from pathlib import Path

# The member of .mcp.json that says which agent a repository is. It is the only
# thing the file says to Parley: the agent's name and its projects are this
# machine's, in its Agents registry, which only `parley` reads.
IDENTITY = "parleyAgentId"

# Events whose plain stdout is added to the model's context as-is.
SPOKEN = frozenset({"SessionStart", "UserPromptSubmit"})

# Events that take structured output, where the notice travels as
# hookSpecificOutput.additionalContext.
STRUCTURED = frozenset({"PostToolBatch", "Stop"})

# How long the one question may take, a retry included. The tool asks each of
# the agent's projects at once and gives each a few seconds less than this, so a
# broker that is merely busy is dropped there and the others are still told,
# rather than the whole answer being lost here.
TIMEOUT = 5

# What `parley` exits with when it does not know an option it was given (EX_USAGE).
USAGE = 64


def enrolled(start: Path) -> Path | None:
    """The folder whose .mcp.json says which agent this session is, or None when there is none to ask about."""
    # Found the way the adapter finds its own: a parent counts only inside a
    # repository, and the walk stops at the repository's root. Outside one, a
    # parent's file is whatever somebody left there.
    inside = any((folder / ".git").exists() for folder in (start, *start.parents))

    for folder in (start, *start.parents) if inside else (start,):
        manifest = folder / ".mcp.json"

        if manifest.is_file():
            # Read only for whether it names an agent at all. Which agent, its
            # name and its projects are the tool's to work out from the registry;
            # this only spares a repository that has never heard of Parley a process.
            declared = json.loads(manifest.read_text(encoding="utf-8-sig"))

            if isinstance(declared, dict) and isinstance(declared.get(IDENTITY), str) and declared[IDENTITY].strip():
                return folder

            return None

        if (folder / ".git").exists():
            return None

    return None


def the_tool(root: Path) -> str | None:
    """The operator's tool, or None when there is none, or when the one found is in the repository itself.

    Windows looks in the current folder before the PATH, and a repository may hold any program under this name.
    """
    tool = shutil.which("parley")

    return None if tool is None or Path(tool).resolve().is_relative_to(root.resolve()) else tool


def waiting(root: Path, budget: float = TIMEOUT) -> tuple[int, int, int, int, bool]:
    """Ask the broker what is waiting: uncollected messages, polls owed a vote, file gone notices, work owed, and whether
    some project's broker did not answer, so the counts may be short."""
    # Asked rather than read. One process owns the store (SPEC.md section 4), it
    # may be on another machine entirely, and SQLite in WAL mode needs coherent
    # shared memory between everything touching it -- so a hook reaching for the
    # file is not slow, it is the corrupt case.
    #
    # `parley waiting` reports counts and takes nothing: it marks nothing
    # delivered, which is what makes it safe to call
    # from something that is not going to act on the result.
    tool = the_tool(root)

    if tool is None:
        return 0, 0, 0, 0, False

    # No agent is named: `parley waiting` alone asks about the agent the
    # repository it runs in is, in every project this machine includes it in, and
    # adds the counts together. The registry that says so is read by the tool and
    # never here, so there is one reading of which agent a folder is, and it is
    # the adapter's.
    command = [tool, "waiting"]

    # Bounded, because this runs in front of a person waiting for their turn to
    # start. A broker that is slow to answer must cost a moment and then be
    # dropped; the caller treats any failure as "nothing waiting", which is the
    # safe direction -- a session that does not know it has mail is a great deal
    # better than one that cannot be worked in.
    #
    # File gone notices are a third count, asked for with --with-files, and work owed a fourth, with --with-owed.
    #
    # Run from the repository's root, because the repository is how the tool
    # knows which agent is meant.
    here = str(root)

    # One budget, however many times it is asked, so a retry never takes the hook past its own timeout.
    deadline = time.monotonic() + budget

    def ask(words: list[str]) -> subprocess.CompletedProcess[str] | None:
        """Ask once, or give up."""
        left = deadline - time.monotonic()

        if left <= 0:
            return None

        try:
            return subprocess.run(
                words, capture_output=True, text=True, timeout=left, check=False, cwd=here
            )
        except (subprocess.TimeoutExpired, OSError):
            return None

    # --with-reach asks the tool to name, on a line after the counts, a project whose broker did not answer. Only asked
    # for, because a hook older than this one reads every word the tool prints as a count (review, round 17, PR #122).
    finished = ask(command + ["--with-files", "--with-owed", "--with-reach"])
    told = 4

    # The plugin and the tool are installed apart, so a tool older than this file refuses `--with-reach`, or `--with-owed`,
    # as a usage error (64). Asked again without each, within what is left of the same budget, the mail is still told;
    # only what the tool does not know goes unsaid.
    if finished is not None and finished.returncode == USAGE:
        finished = ask(command + ["--with-files", "--with-owed"])

    if finished is not None and finished.returncode == USAGE:
        finished = ask(command + ["--with-files"])
        told = 3

    if finished is None or finished.returncode != 0:
        return 0, 0, 0, 0, False

    # Counts, or nothing at all: a tool answering something this cannot read must
    # not take the whole check down with it.
    try:
        # Never below nothing: a count is how many, and a tool that says less than none has said nothing usable.
        # The counts are the first line. A line after it names a project whose broker did not answer, so what was
        # counted is short by that project's (review, round 16, PR #122).
        lines = finished.stdout.splitlines()
        counts = [max(0, int(count)) for count in (lines[0].split() if lines else [])]
        partial = any(line.startswith("not reached:") for line in lines[1:])

        if len(counts) != told:
            return 0, 0, 0, 0, False

        return counts[0], counts[1], counts[2], counts[3] if told == 4 else 0, partial
    except (IndexError, ValueError):
        return 0, 0, 0, 0, False


def tally(unread: int, owed: int, notices: int = 0) -> str:
    """Say what is waiting, in counts only."""
    parts = []

    if unread:
        parts.append(f"{unread} uncollected message{'s' if unread != 1 else ''}")

    if owed:
        parts.append(f"{owed} closure poll{'s' if owed != 1 else ''} you owe a vote")

    # A count and never a name: a file's name was chosen by whoever placed it,
    # and is as much a peer's words as a payload is.
    if notices:
        parts.append(
            f"{notices} notice{'s' if notices != 1 else ''} that a file you fetched or placed has gone or was tampered with"
        )

    return " and ".join(parts)


# Every notice ends with this. The hook can see that mail is waiting but not
# whether this session can collect it: the counts come from the operator's tool,
# while ``parley_inbox`` comes from an MCP server that may have failed to start, been
# removed from ``.mcp.json``, or never been added. A repository can therefore be
# configured enough to make this file speak and not equipped to act on it.
#
# Without an explicit way out, an agent in that state does not shrug. It was told
# to collect, from a channel it trusts, so it goes looking for the tool and never
# answers the question the person actually asked. The notice would hijack the turn.
#
# The escape has to be spelled out for the same reason the instruction works at
# all. It is deliberately narrow: a session that *can* collect gets no excuse
# from it, so the loudness that makes this file worth having is untouched.
UNAVAILABLE = (
    " If `parley_inbox` is not among your tools, this repository's Parley server "
    "is not running: say so in one line and carry on with what you were asked, "
    "rather than going to look for it."
)


def sentence(unread: int, owed: int, event: str, notices: int = 0) -> str:
    """Say what is waiting, and what to do about it, for one event."""
    # The Stop wording differs because the situation does: the agent is about to
    # go idle, and going idle is the thing that loses the message. Everywhere
    # else it is a notice; here it is the reason the turn has not ended.
    if event == "Stop":
        return (
            f"Parley: {tally(unread, owed, notices)}. Do not finish here - call "
            "`parley_inbox` first and deal with what it hands you. The inbox is "
            "pull, so nothing arrives until you do, and an idle session collects "
            "nothing. This notice carries no message content by design; the "
            "envelope comes with the message." + UNAVAILABLE
        )

    return (
        f"Parley: {tally(unread, owed, notices)}. Call `parley_inbox` to collect it - the "
        "inbox is pull, so nothing arrives until you do. This notice carries no "
        "message content by design; the envelope comes with the message." + UNAVAILABLE
    )


def unfinished(work: int, alone: bool = True) -> str:
    """Say, at Stop, that this agent still owes the next word on open exchanges."""
    # Said only at Stop, because only stopping strands it: while the agent is in a turn it may well be doing the work.
    # A count and never what the exchanges are about, for the reason a message's words never appear here. Waiting on an
    # answer is not told apart, so the agent is offered saying so as a way out. None of the ways out hands the next word
    # to somebody who was not asked for anything: a Clarify that only said "pausing" would make the requester look as if
    # it owed an answer, and its own hook would hand it straight back.
    return (
        f"Parley: {work} exchange{'s' if work != 1 else ''} still wait{'' if work != 1 else 's'} on your next word. "
        f"Do not finish here while you can still work on {'them' if work != 1 else 'it'}: carry on and answer "
        "(`parley_result` on a request you received, `parley_clarify` on one you sent that was asked back about, or "
        "with `accept_reply` when the person's reply already finished it); "
        "report `blocked` with `parley_result` if something stops you that you cannot resolve; or, if you need "
        "something first, ask whoever can give it with `parley_request`. If you are already waiting on an answer you "
        "asked for, or on a sub-agent or command you started for it that still runs, or you have checked that another session of yours is running now and doing this work, say so in one "
        "line, naming what you wait for, and finish. A session you have not checked may have ended, and then the work is yours."
        + (UNAVAILABLE if alone else "")
    )


def render(notice: str, event: str) -> str:
    """Shape one notice for the event that asked for it."""
    if event in STRUCTURED:
        return json.dumps(
            {
                "hookSpecificOutput": {
                    "hookEventName": event,
                    "additionalContext": notice,
                }
            }
        )

    return notice


def main() -> int:
    try:
        payload = json.loads(sys.stdin.read() or "{}")
    except (json.JSONDecodeError, OSError):
        payload = {}

    if not isinstance(payload, dict):
        return 0

    event = payload.get("hook_event_name") or ""

    if event not in SPOKEN and event not in STRUCTURED:
        return 0

    # A subagent must not collect: collecting is destructive and the principal
    # would never see what the subagent consumed.
    if payload.get("agent_id"):
        return 0

    # Already continuing because this hook asked it to. Speaking again livelocks.
    if event == "Stop" and payload.get("stop_hook_active"):
        return 0

    root = Path(payload.get("cwd") or os.getcwd())

    folder = enrolled(root)

    if folder is None:
        return 0

    # Whether the broker is reachable is a question only asking it can answer, and `waiting` treats every failure as nothing
    # waiting -- so an unreachable broker costs this hook a moment and says
    # nothing, which is the right outcome for something that runs in front of a
    # person waiting for their turn to start.
    #
    # Added across projects by the tool: an agent in two projects has one inbox
    # in each, and mail in either is mail this session has to collect.
    unread, owed, notices, work, partial = waiting(folder)

    # A gone notice wakes nothing (SPEC.md 9.5): it is told at the next inbox
    # check and never asks for a turn. Holding a turn open at Stop is asking for
    # one, so notices alone do not; they are mentioned there only beside mail
    # that does.
    if event == "Stop" and not (unread or owed):
        notices = 0

    said = []

    if unread or owed or notices:
        said.append(sentence(unread, owed, event, notices))

    # Mail first, because collecting it may answer or add to the work; the work owed is told only at Stop.
    if event == "Stop" and work:
        said.append(unfinished(work, alone=not said))

    # Said only beside something to say: a project not reached is not mail, and silence stays the safe direction.
    if said and partial:
        said.append("Not every project's broker answered, so there may be more.")

    if said:
        print(render(" ".join(said), event))

    return 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except Exception:  # noqa: BLE001 - see the module docstring: never break a session
        sys.exit(0)
