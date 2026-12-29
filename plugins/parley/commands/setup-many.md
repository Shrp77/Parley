---
description: Configure several repositories as Parley agents in one pass, choosing them from a picker.
disable-model-invocation: true
---

# Set several repositories up as Parley agents

`/parley:setup` enrolls one repository, running the same `parley enroll` this command does, and ends with a restart. Running
it once per repository works, and stops working somewhere around the fourth: it costs a session,
a restart and a person's attention each time.

This command does the part that batches. `parley enroll` writes this machine's Agents registry
(`node.json`), each repository's plain `parley` entry and identity, the one line in its standing
instructions pointing to `.parley/peers.md`, and `.parley/peers.md` and `.parley/files/.gitignore`
when they are missing - none of which need the tools bound, which is why they can all happen before
any restart. No roster is written into any repository, so an agent joining later changes none of
these files. What it does not do is the two things that cannot be batched: the `owns` line, which
each agent is asked for once it is running, and moving an older Peers section with
`/parley:write-peers`, which needs a live session in that repository.

When the repositories are Antigravity agents, add `--command agy` to the enrolment, so each one's
pointer line goes into `AGENTS.md` (or `GEMINI.md` where only that one is there) and its plain
`parley` entry also goes into `.agents/mcp_config.json`, where Antigravity reads its servers.
Without it, the pointer would go into `CLAUDE.md`, which Antigravity does not read. The person also
adds `mcp(parley/*)` to `permissions.allow` in `~/.gemini/antigravity-cli/settings.json`, once on the
machine; the enrolment says so, and neither it nor you write that file. docs/runners.md in Parley's repository says what
else Antigravity may do by itself in its `auto` mode, and how to turn that off.

It is a verb on the `parley` command rather than a script beside this file, because .NET is the
only runtime a deployment is guaranteed to have - nothing is an agent without `parley-mcp` on
PATH, and that arrives through `dotnet tool install`. The `parley_waiting` hook is Python and is
written to fail silently when its interpreter is missing, which is survivable for a mail check
and not for a program that writes configuration into eleven repositories.

## 1. Check the server is installed

```
dotnet tool list --global
```

Look for `parley.mcp` and `parley.cli`. If either is missing, `/parley:setup` step 1 has the build-from-clone
instructions; this command does not install anything. A broker also has to be running before any
of these repositories can connect - `parley autostart install` serves every project this
machine names - but that is needed at restart time, not now.

**Ask which project they join.** `parley project list` names the projects on this machine. The
command below takes `--into <project>` to add every repository it enrols to that project. Without
it they are enrolled on this machine and in no project yet, and each is added later with
`parley enroll <folder> --into <project>`. Nothing about a project is written into a repository,
so the same repositories can be added to a second project the same way.

A project another machine's broker serves is not in `parley project list`. Ask the user
to run `parley connect <account>@<that machine>` once in a terminal of their own, because SSH asks
for their password. Its last line says whether Parley on this machine keeps the connection open, and gives the command to run if
not. Have the user run that before step 2, and give the connection half a minute to open: `--into` finds the projects by name only while the connection is open. Only for an SSH tunnel the user keeps
themselves does the command below take `--broker <address>` with the tunnel's local end, for example
`--into acme --broker http://127.0.0.1:19100`. Parley asks that broker which project it serves
before it records anything.

## 2. Enrol them

```
parley enroll <directory holding the repos> --into <project>
```

One verb. It lists every git repository directly under that directory and **asks which ones to
enroll** - arrow keys to move, space to tick, `a` all, `n` none, enter to confirm, escape to back
out. Then it puts the ticked ones in this machine's Agents registry, adds them to the project, and
starts each so that it registers there.

**Each agent is named by what this machine already calls it, or else from its folder name.**
A scan takes no `--name`. To rename one afterwards, run `parley enroll --rename <folder> --name <role>`;
see `/parley:setup` step 3. `parley enroll <folder> --leave <project>` takes one out of a
project, and `parley enroll --forget <folder>` takes it out of this machine's registry once it is in
no project.

**Nothing is ticked to begin with.** A scan finds every checkout under a directory and most are
usually not meant to be agents. Repositories this machine has already enrolled are marked so,
because leaving a working agent unticked is how one quietly stops being offered.

**Repositories set up before the Agents registry** have `.mcp.json` entries named
`parley-<project>`. Enrolling refuses those and says to move them instead: `parley enroll --move`
shows the plan for every one this machine lists, and `parley enroll --move --apply` does it. It
keeps each agent's name, projects and ownership lines (except a line for a project whose broker did not answer,
which is printed for the person to keep), and lists the Claude Code settings the person
must change (tool permissions become `mcp__parley__*`). An install can do the move too:
`install.ps1 -Migrate -Yes` on Windows, or `install.sh --migrate --yes` on Linux and macOS. See
`/parley:setup` step 3.

**The picker needs a terminal.** In a script or CI, pass `--all` or `--none`. The terminal (`parley-terminal`)
has the same picker inside a project, as **Agent > Enroll agents from folders** (`Alt+f`), with a folder browser
in front of it - on a machine where the user is at a keyboard, that is the easier way in.

**`--describe` says what would change and changes nothing.** Read it with the user before the real
run. Three behaviours are worth knowing so the output is not surprising:

- **An older `## Peers` section is left exactly as found.** That block holds three kinds of
  line and only two of them belong to any tool: the frame, the roster, and whatever the project
  has added about how the roster is to be read. Nothing there can tell the third from the second,
  so it never rewrites any of them - it says the repository has an older section and moves on.
  Those repositories need `/parley:write-peers` in step 3, which moves the project's lines to
  `.parley/peers.md` and leaves the pointer in their place.
- **`.mcp.json` is given only an identity and one plain `parley` entry.** It is written only when
  something in it needs fixing: no `parley` entry, no identity, a `parley` entry that starts
  something besides the plain adapter, or `PARLEY_` settings Parley refuses there. Other servers
  are left alone. A repository whose file is already right is not written at all.
- **Validation is whole-run and happens before any write.** A bad name in the ninth repository
  stops the first eight from being written, because a half-enrolled set is worse than none: the
  repository that did not get its entry looks exactly like one nobody meant to include.

**Enrolling is the consent to start it.** A repository in a project can be started by a peer's
request in that project with nobody watching, which spends whatever that agent costs to run. The command says so,
and names how many it is about to start, before it configures anything.

## 3. Start, register, and move older sections

Enrolment prints this, and it is the part that has to be done in order:

1. A broker running, and this machine's node with it. `parley autostart install` serves every
   project on this machine from one process that starts again at every logon. One process,
   because a node that is not running leaves every repository you just enrolled reading as
   startable and never started. (`parley serve --project <name>` serves one project alone and is
   for testing only.)

   `node.json` sits beside the projects at the root, and this machine's one node starts every
   project's agents from it. A machine with agents and no broker of its own runs
   `parley autostart install --agent-only` instead, which starts `parley up --keep-trying` at
   logon: one node that joins every project its agents are in. `parley up --project <project>
   --broker <address>` runs the agents of one project alone, over an SSH tunnel the user keeps themselves.
2. Each repository started by the enrolment, and **registered**. Enrolment starts them itself and
   reports which ones registered - one reported as *not registered yet* has not failed, it simply had not
   registered by the time the command stopped waiting. A session already open in a repository
   loads its first `parley` entry only when it restarts, which is the likeliest reason for one that
   is not seen.
3. `/parley:write-peers` in each repository the enrolment said has an older `## Peers` section,
   and in no other. A repository given the pointer needs nothing more: its agent learns who its
   peers are from `parley_agents` whenever it asks.
