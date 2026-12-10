---
description: Set this repository up as a Parley agent - check the tools are installed, enroll the repository, and name the peers.
disable-model-invocation: true
---

# Set this repository up as a Parley agent

Parley lets an agent in this repository request work of an agent in another repository, or
something it knows, and receive the result. Parley gives neither a way to see or edit the other's
files; what each can touch on disk is up to its own client's permissions.
Getting there takes three things: the tools on PATH, this repository enrolled on this machine and
added to a project, and a note telling this agent that a peer exists. `parley enroll` does the middle
one. Nothing here is written by hand.

**For one repository.** Several at once is `/parley:setup-many`, and the difference is not
convenience: `/parley:write-peers` reads the live roster, so every agent that registers makes
every block already written stale. Onboarding repositories one at a time rewrites the first
one's block once per repository that follows it.

Work through the steps below with the user. **Ask before running anything that installs
software or writes a file.** This command deliberately grants no pre-approved tools: it
installs global .NET tools and configures a repository the user may already have configured, and
both belong in the normal permission flow.

## 1. Check the tools are installed

```
dotnet tool list --global
```

Look for `parley.mcp` and `parley.cli`. Enrolling needs both: `parley-mcp` is the server this
repository's `.mcp.json` starts, and `parley` is the command that does the enrolling. If both are there, go
to step 2.

If either is missing, Parley is in alpha and **not yet published to NuGet**, so installing it
means building it from a clone. The clone's install script does it all - the tools, the broker
registered to start at logon, and a check that the broker answers. Tell the user that, show them
these commands, and ask before running them:

```
git clone https://github.com/Shrp77/Parley
cd Parley
./install.ps1        # Windows
./install.sh         # Linux, macOS
```

If the user already has a clone, skip the `git clone` and run the rest from it.

## 2. Check there is a project

A broker serves projects, and a repository is added to one or more. If nothing is listening, nothing
works. The install script registers a broker that serves every project this machine names, so what
is usually missing is a project:

```
parley project list
```

If it names none, have the user name one on the first screen of the terminal:

```
parley
```

or in the web console at <http://127.0.0.1:5280>, on the projects list. On Linux and macOS the
install leaves the terminal out by default, so the web console is the one there. Those are the
only places a project is created - there is no command-line verb for it, so do not offer one. The broker starts the project within seconds. If a broker is running, show the user who
is already registered before they go on:

```
parley registry
```

Ask the user which project this repository should join. Step 3 names it with `--into`. A repository can
be in more than one project; each is added the same way, one at a time.

**If the project is served by another machine's broker**, this machine names no project of its own,
and `parley project list` names none: that is expected, so do not ask the user to create one. The
user reaches that broker through an SSH tunnel (`ssh -N -L 19100:127.0.0.1:19100 user@that-machine`),
and step 3 adds `--broker` with the tunnel's local end:

```
parley enroll <this repository's folder> --into <project> --broker http://127.0.0.1:19100 --name <role>
```

Parley asks that broker which project it serves before it records anything, so a tunnel to the wrong
broker is refused.

## 3. Enroll this repository

Pass this repository's own folder, the project it joins, and the name it should have:

```
parley enroll <this repository's folder> --into <project> --name <role>
```

Pointed at a folder of checkouts instead, it finds the repositories in it and asks which to enrol;
`--all` or `--none` answers for every one, and that is `/parley:setup-many`'s job.
Preview it first with `--describe`, which says what would change and changes nothing. The terminal's
*Enroll agents from folders* (Alt+f) and the web console's *Register an agent* do the same.

Enrolling:

- puts this repository in this machine's Agents registry (`node.json`) under one name, with how to
  start it. That is the consent to start it. A peer's request may then start this agent with
  nobody watching, which spends whatever the agent costs to run. The command says so before it
  configures anything, and **the user should be told this before they confirm**;
- with `--into`, adds it to that project in the registry, and starts it once so that it registers
  there;
- gives this repository's `.mcp.json` its identity (`parleyAgentId`) and one plain `parley` entry,
  writing the file only when something in it needs fixing: no `parley` entry, no identity, a
  `parley` entry that starts something besides the plain adapter, or `PARLEY_` settings Parley
  refuses there. Nothing else goes in the file: no name, no project, no ownership line. Other
  servers in it are left alone. Enrolling again, on another machine or into another project,
  changes no repository file whose `.mcp.json` is already right;
- writes the peers frame into `CLAUDE.md` (or `AGENTS.md` if that is what the project uses) when
  the file has no `## Peers` section. An existing section is left exactly as found.

When the peer is not Claude Code but Antigravity, add `--command agy` to the enrolment. The peers
frame then goes into `GEMINI.md` (or `AGENTS.md`) rather than `CLAUDE.md`, and the plain `parley`
entry is also written into Antigravity's own MCP settings (`.agents/mcp_config.json`), where it reads
its servers. The registry records that launch command, so later starts use Antigravity too.

To add it to another project later, run `parley enroll <folder> --into <other project>`. It asks for
nothing the registry already holds. `parley enroll <folder> --leave <project>` takes it out of one
project and leaves its others alone. `parley enroll --forget <folder>` takes it out of this
machine's registry altogether, and is refused while it is still in any project.

Nothing starts the agent until this machine's node runs. `parley up`, with no project named, joins
every project this machine's agents are in. Add `--keep-trying` when a broker may not be reachable
yet, such as a tunnel still coming up: the node waits for it rather than stopping. It also waits for an
Agents registry it cannot read, offering nothing until the file reads; without it, an unreadable
registry stops `parley up` at the start, naming the file. To run the agents
of one project another machine's broker serves, alone, give its name and the tunnel's address:
`parley up --project <project> --broker http://127.0.0.1:19100`. A machine that only runs agents,
with no broker of its own, starts that node at logon with `parley autostart install --agent-only`.

**The agent name** is the `--name` you give. Without one it is the name this machine already gives
this repository, or else the folder name, lower-cased with anything else turned into a hyphen. It
should name the domain this repository owns, such as `orders`, `billing` or `inventory`, not the
directory, the framework or the model. To rename it later, run
`parley enroll --rename <folder> --name <role>`; the new name takes effect at the agent's next
start, and the agent keeps its identity and everything it was party to. A name is held by one
repository on a machine. One that another repository holds is refused, and the holder is named.
The name lives in this machine's registry, never in the repository, so a commit cannot change what
an agent is called.

### A repository set up before the Agents registry

An older `.mcp.json` has entries named `parley-<project>`, or sets the agent's name in an entry.
This version does not obey it: the Parley server starts, attaches nothing, and its tools say to run
the move. Move it rather than enrolling it again, so the agent keeps its name, its projects and its
ownership lines:

```
parley enroll --move
parley enroll --move --apply
```

The first shows the plan for every repository this machine lists and changes nothing. The second
does it. `parley enroll <folder> --move [--apply]` does the same for one repository, and
`--name <role>` picks the name when its old entries used different ones. The install script can
run it too (`install.ps1 -Migrate -Yes`, or `install.sh --migrate --yes`).

The move rewrites `.mcp.json` to the plain shape above. That is a change to a tracked file, so
commit it. It also renames the user's server approvals where Claude Code keeps them, so they are
not asked again: in the repository's `.claude/settings.local.json` and that folder's entry in
`~/.claude.json`, an approved `parley-acme` becomes `parley`, and a turned-down one leaves `parley`
turned down. It adds no approval the user did not have, and the plan shows each change first.
Everything else it lists for the user to change:

- a tool permission such as `mcp__parley-acme__*` must be allowed again as `mcp__parley__*`;
- an `enabledMcpjsonServers` in another settings file, such as `.claude/settings.json`, that names
  `parley-acme` must name `parley` instead, or the server is not approved;
- a `disabledMcpjsonServers` that names `parley` stops the move until it is taken out.

**The `owns` line is not written by enrolling, and not by you.** Once the agent attaches, Parley
asks it what it owns and what it does not, and the answer is the line. With the project's Auto
Accept switch on (the default) the answer is recorded at once, marked `automatic`; with it off the
user accepts it from the ownership review. Either way the user can see and correct it on every
surface, so tell them to check it once the agent has answered. Do not ask the user to write one
and do not put a guess of your own in `.mcp.json`: a line invented here would stand where the
agent's own statement belongs, and the record of who said it would be wrong.

### The file is per branch, and that is a trap

`.mcp.json` is a tracked file in most repositories, so **which branch is checked out decides
whether this agent has a Parley server at all**. Enrolled on a feature branch, the entry is on disk while that branch
is out and gone the moment somebody switches to one that predates it - and the agent is then
simply absent. Nothing errors. The session starts, the tools are not there, and the request a
peer sent it waits, flagged to the person running the deployment as never collected.

It is worse than it first looks, because a session reads `.mcp.json` **once, at startup**. Fixing
the file, or switching to the branch that has it, does nothing for a session already running:
`claude mcp list` will report the server connected - that is a separate process reading the
current file - while the session beside it still has no Parley tools at all. The two claims look
identical and are not.

So say this to the user when the entry is written on anything but their mainline: get the commit
onto the branch everything else is cut from, and restart the session afterwards.

## 4. Check the broker is reachable

`parley registry` answers if a broker is running, and says how to start one if not -
`parley --project <name> registry` when this machine names more than one project and this
repository is in several. Do this before
the restart rather than after: with no broker answering, the Parley server starts but every tool
says the broker cannot be reached, which the user meets as a plugin that installed and did
nothing.

## 5. Restart

MCP servers are launched when Claude Code starts, so the tools appear after a restart. Only the
first time matters: once the `parley` entry is there, adding the repository to another project or
taking it out of one reaches the running session within a minute, with no restart. A rename waits
for the agent's next start.
Tell the user to restart, then check `/mcp` shows the Parley server connected, under the key
`parley`. Its tools are always `mcp__parley__*`, whatever projects the repository is in.
`parley_agents` then lists the roster, which is who this agent can address and therefore does not
include itself. Its own absence is the designed behaviour rather than a registration that failed -
the roster is refused to a caller with no open stream, so a roster that came back at all is the
proof that this agent attached.

## 6. Name the peers, in the session that comes back

**This one is the user's to run, and it happens after the restart.** `/parley:write-peers` is
marked `disable-model-invocation`, so this agent cannot invoke it - and the session reading
these instructions will not survive the restart to relay it either. So say it before
restarting, as part of handing over:

> Once you have restarted and `/mcp` shows Parley connected, run `/parley:write-peers`.

If no other repository is registered yet - the usual case when this is the first one being set
up - there is nothing for it to write, and it should be run again once the other side is
enrolled. It builds the block from the live roster rather than from memory, which is the whole
reason it is a command and not a paragraph in this file.

Do not let the user skip it permanently. Binding the tools tells this agent *how* to ask; it
does not tell it *that there is anyone to ask*. An agent with the tools bound and no idea a peer
exists will answer from this repository and guess at the rest, which is the failure Parley
exists to prevent, reached by installing it correctly and stopping one step early. The frame
that enrolling wrote is what makes stopping here survivable rather than silent: it tells an agent
that peers exist and that it must not invent them, and its placeholder line names the one command
that completes it.
