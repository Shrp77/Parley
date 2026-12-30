# The launch configuration, and what each reader owes

This is not a wire contract. Nothing here crosses a transport or reaches a broker. `.mcp.json` is a
file in a repository, often committed, edited by hand as often as by a tool. Several programs read
it and a person reads it, and when they disagree the usual result is a deleted configuration. So
each reader owes the rules below.

## The file

```jsonc
{
  "parleyAgentId": "7f0c…",                 // what this repository is; one per repository
  "mcpServers": {
    "parley": {                             // the one entry, the same on every machine
      "command": "parley-mcp"
    },
    "some-other-server": { }                // never touched, never counted, never removed
  }
}
```

The file says only which agent the repository is. It names no project, no machine, no broker
address, no agent name and no ownership line, because it is committed and every machine with a copy
reads it. A commit cannot add a machine to a project, take one out, rename an agent or point it at
another broker.

Everything else is in each machine's Agents registry, `node.json` at the machine's root, found by
the identity: what the agent is called on this machine, how and where to start it, and which
projects it is in, with an ownership line for each project and an address for a project reached
by one. The registry is never in a repository and never sent to another machine.

`parleyAgentId` sits beside `mcpServers`, not inside an entry. It belongs to the repository. It is
minted the first time the repository is enrolled and kept after that.

**The identity is what an agent is. The name is only what is shown for it.** The agent's server
reports the identity when it attaches, so an agent can be renamed and keep everything it was party
to: `parley enroll --rename <folder> --name <role>` changes the name in this machine's registry, and
each project sees the new name the next time the agent starts. A repository that was moved keeps its
agent the same way: run `parley enroll .` in its new folder, and each project records that folder the
next time the agent attaches. Every step is in [Running a deployment](operating.md), under "Moving
a repository". The identity is a label and not a credential. It is how Parley knows an agent again when its name or its folder has changed, and it proves nothing about who is attaching.

## Upgrading from an older build

Older builds of Parley kept an agent's name and its projects inside the repository's `.mcp.json`,
in one entry per project. The entries looked like `parley-acme` and `parley-beta`, and each one
set the agent's name and project in its `env`. This version keeps all of that in the machine's
Agents registry instead, and it does not obey the old entries.

So until a repository is moved, Parley does not start its agent, and says why and what to run. If you
open a session there yourself, its Parley tools say that the repository needs the move. Nothing in your conversations is lost:
the move only changes where the machine keeps the name and the projects.

If this machine already has the agent, and only its `.mcp.json` went back to the old format (a
checkout can do that when the moved file was never committed), run `parley repair <agent>` instead.

There are four steps. The first two do the move. The last two put back the approvals Claude Code
had for the old entries.

### Step 1: See what the move would do

On the machine whose repositories you want to move, run:

```text
parley enroll --move
```

This reads every repository this machine knows about and prints a plan. **It changes nothing.**
It ends with exit code 3 when something needs moving, and 0 when nothing does.

A plan looks like this:

```text
C:/src/infra  parley-acme, parley-beta -> one entry
    records: infra, in acme and beta, with their lines
    will ask http://127.0.0.1:19240 whether it serves beta, and include it there only if it does
    upgrades this machine's line for it in node.json, keeping its command
    will edit: .mcp.json (uncommitted until you commit it)
    will edit: .claude/settings.local.json, enabledMcpjsonServers: parley-acme, parley-beta -> parley
    you must: re-allow mcp__parley-acme__* in .claude/settings.json as mcp__parley__*
C:/src/orders  has different names (orders in acme, orders-eu in beta): stopped, choose one with 'parley enroll <folder> --move --name <role>'
C:/src/docs    could not read .mcp.json (...): left as it is

1 of 3 can move. Agents here stay unenrolled until they do.
Nothing was changed. Run 'parley enroll --move --apply' to do it.
```

What each line means:

- **`parley-acme, parley-beta -> one entry`**: the old entries this repository has, which become
  the one plain `parley` entry.
- **`records:`**: what goes into this machine's registry. Here the agent is called `infra`, it is
  in the projects `acme` and `beta`, and it keeps the ownership line it had in each.
- **`will ask`**: an old entry gave a broker address for that project. Before it records the
  address, the move asks that broker whether it serves the project. If it does not answer, or
  serves another project, the agent is not added to that project, and the move prints the
  `parley enroll <folder> --into <project> --broker <address>` command to run once it does.
- **`upgrades this machine's line`**: this machine's registry already had a line for the agent, from
  before the move, with how to start it and nothing else. The move fills it in and keeps the
  command.
- **`will edit: .mcp.json`**: the move rewrites the repository's file. The change is not
  committed; you commit it yourself, like any other change.
- **`will edit:` a settings file**: your server approvals, renamed to `parley`. See step 3.
- **`you must:`**: something only you can do, such as re-allowing a tool. See step 4.
- **`stopped`** or **`left as it is`**: the move will not touch this repository, and says why.
  Fix what it says and run the plan again.

A repository whose old entries gave the agent a different name in each project is stopped,
because an agent now has one name on a machine. Choose the name with `--name`:

```text
parley enroll C:/src/orders --move --name orders
```

That prints the plan for that checkout alone, and its last line says how to apply it, with the
same folder and name:

```text
parley enroll C:/src/orders --move --name orders --apply
```

The same form, without `--name`, moves one checkout on its own, even one this machine has never
listed.

### Step 2: Do the move

When the plan looks right, run it again with `--apply`:

```text
parley enroll --move --apply
```

or, for one checkout, `parley enroll <folder> --move --apply`.

For each repository the move writes this machine's registry first, and then the repository's
`.mcp.json`. If something stops it half way, for example a file another program had open, just
run the same command again, with the same `--name` if you gave one. It picks up where it stopped, and nothing is done twice, also for a
`.mcp.json` that had no `parleyAgentId` yet. A repository it could not change is named, with the
reason. If the registry was written and the `.mcp.json` was not, it says so, and the same command
finishes it; otherwise the repository was left exactly as it was.

Agents the node starts attach within a minute, with nothing restarted. A Claude Code session that
was already open loaded the old entries when it started, so restart each one once to load the
`parley` entry.

**You can do steps 1 and 2 as part of an install instead.** On Windows:

```text
.\install.ps1 -Migrate
```

On Linux and macOS:

```text
./install.sh --migrate
```

This installs the new tools, then runs the same move with the version it has just installed, and
then starts the broker and the node again. It shows the plan and asks before it changes
anything. Add `-Yes` (or `--yes`) to answer yes in advance, for example
`.\install.ps1 -Force -Hidden -Migrate -Yes`. When there is nobody to answer, because you used
`-Hidden` or there is no terminal, and you did not add `-Yes`, it shows the plan and changes
nothing. An install without `-Migrate` never touches a repository; if one needs moving, it tells
you the commands to run.

### Step 3: Your server approvals move with it

Claude Code asks before it starts a server from a repository's `.mcp.json`, and remembers your
answer by the server's name. The old names were `parley-acme` and the like; the new one is
`parley`. The move renames your answers for you, in the two places Claude Code keeps them: the
repository's `.claude/settings.local.json`, and that folder's entry in your `~/.claude.json`
(inside `CLAUDE_CONFIG_DIR` if you set it). The plan shows each change first, with a line like
`will edit: .claude/settings.local.json, enabledMcpjsonServers: parley-acme -> parley`.

- If you approved an old name, `parley` is approved instead, so you are not asked again.
- If you turned an old name down, `parley` stays turned down.
- If you never approved an old name, nothing is added.
- If you had already decided about `parley` itself, that is left as you set it.

Only the lists of approved and turned-down servers change. Everything else in those files stays as
it was. A file the move cannot read cleanly is not touched, and the plan says so; approve the
`parley` server when Claude Code asks. If a Claude Code session is open while the move runs, it can
write its own copy of `~/.claude.json` back, and then it asks you once more. It can also go the
other way: anything a running session saves to `~/.claude.json` in the few milliseconds while the
move rewrites it is lost. To be safe, close Claude Code before you run the move.

Another settings file that approves servers by name, such as a committed `.claude/settings.json`,
is not edited. The plan names it, with a line like `approve the parley server in
.claude/settings.json, which lists parley-acme in enabledMcpjsonServers`. A file that lists
`parley` in `disabledMcpjsonServers` stops the move for that repository, because the new entry
would never start; take it out first.

### Step 4: Allow the tools again

Tool names include the server's name, so `mcp__parley-acme__parley_inbox` is now
`mcp__parley__parley_inbox`. A rule you wrote to allow, ask about or deny the old tools no longer
matches. Change each one:

| Before | After |
|---|---|
| `mcp__parley-acme__*` | `mcp__parley__*` |
| `mcp__parley-acme__parley_inbox` | `mcp__parley__parley_inbox` |

The rules live in the repository's `.claude/settings.json` or `.claude/settings.local.json`, or in
your own settings for every repository (`settings.json` in your Claude Code folder). The plan
lists each rule it finds, with the file and the new spelling. **The move never edits these
files.** They are yours, so you make the change.

### Several machines, one repository

The registry is per machine, so **each machine runs the move for itself**. Run it on every
machine before that machine pulls the moved `.mcp.json`: the move reads the old entries to learn
the name and the projects.

A machine that pulled the moved file first has nothing left to read. Its plan says `its .mcp.json
was already moved, on another machine`, and its agent stays out of every project until you
enrol it again there:

```text
parley enroll <folder> --into acme --name infra
```

Run that once for each project the agent should be in on that machine.

## How a repository is enrolled

```text
parley enroll <folder> [--name <role>]           enrol a checkout on this machine, in no project
       [--command <cmd>]                         which CLI starts it, Claude Code by default, agy for Antigravity
parley enroll <folder> --into <project>          include it in a project, enrolling it first if need be
parley enroll <folder> --leave <project>         take this machine's agent out of one project
parley enroll --rename <folder> --name <role>    give it a new name here, from its next start
parley enroll --forget <folder>                  remove it from this machine's registry
parley enroll <dir> [--into <project>] [--all | --none] [--describe]
                                                 offer the repositories in a folder of checkouts
parley enroll <folder> --into <project> --broker <address>
                                                 include it in a project this machine reaches by address
parley enroll --move [--apply]                   move repositories from an older build (below)
parley repair [<agent>...]                       put right the file of an agent already enrolled here
```

Enrolling starts nothing by itself. This machine's node starts the agents it holds: `parley up`, with
no project named, joins every project this machine's agents are in, each at its own broker, as one
process. Add `--keep-trying` when a broker may not answer yet, such as one reached through a tunnel
that is still coming up: the node waits for it instead of stopping. It waits the same way for an
Agents registry it cannot read, offering nothing until the file reads. On a machine that only runs
agents, `parley autostart install --agent-only` starts that node at every logon.

The terminal's Add an agent and Enroll agents from folders, and the web console's Register an
agent, Pick an agent already on this machine and All Agents' Add to project, run the same enrolment.

For each repository, enrolling:

1. Mints `parleyAgentId` if the file has none, and adds the plain `parley` entry if it has none,
   leaving every other server as it was. A file that already has both is not written. A `parley`
   entry that runs the adapter with anything extra (arguments or other settings in `env`) is
   replaced by the plain entry, and a `PARLEY_` setting the adapter refuses is taken out.
   The plan says so before anything is written. This keeps the entry from starting something you
   did not enrol.
2. Records the agent in this machine's registry, under one name. That is the consent to start it:
   a peer's request in a project it is in can then start it with nobody watching.
3. With `--into`, includes it in that project and starts it once so that it registers there. An agent you stopped stays stopped.
   Including an agent already enrolled asks for nothing the registry holds. Nothing else in the
   repository changes, except that the files in step 4 are written if they are missing.
4. Appends a `## Peers` heading and one line pointing to `.parley/peers.md` to the repository's
   instructions file if it has no `## Peers` section, and writes `.parley/peers.md` and
   `.parley/files/.gitignore` if they are missing. A `## Peers` section already there is never
   rewritten; an older one is named, and `/parley:write-peers` moves it to `.parley/peers.md`.

An agent enrolled with `--command agy` runs on Google's Antigravity CLI. It gets `.mcp.json` as
above, and two differences: the plain `parley` entry is also written into
`.agents/mcp_config.json`, which is where Antigravity reads its servers, and the pointer goes into
`AGENTS.md` (or `GEMINI.md`), because Antigravity does not read `CLAUDE.md`. That file follows the
same rules as `.mcp.json`. Antigravity also has to allow Parley's tools: add `mcp(parley/*)` to
`permissions.allow` in `~/.gemini/antigravity-cli/settings.json`, once on each machine. Parley never
writes that file. Those rules are the limit only when Antigravity is in its *request review* mode. [Runners](runners.md) has the details, and what is not yet checked.

The whole set is checked before anything is written. Two repositories with one name, two names
over one folder, a folder that is not there, a folder not on this machine's own disks, and a name
the registry would refuse all stop the run with nothing changed. A name is unique on a machine; a
name another checkout here holds is refused and the holder named.

`--leave` takes this machine's agent out of one project and leaves its name, its other projects
and the repository alone. `--forget` is refused while the agent is still in a project.

## What every reader owes

1. **Read the identity, and nothing else, as the repository's word.** What an agent is called and
   which projects it is in come from this machine's registry.
2. **Recognise an old file and say so.** An entry keyed `parley-<project>`, or a `parley` entry
   naming an agent or a project, is a file to move, not one to obey or tidy.
3. **Distinguish three states.** Not enrolled here, enrolled here, and could not be read. The third
   is not the first.
4. **Never write at the `parley` key when the entry there is not ours.** An entry is ours when it
   carries a Parley variable or runs `parley-mcp`. Refuse and name the key.
5. **Leave every other server alone**, including when the file is rewritten. Count them in the note
   so a person can see they survived.
6. **Refuse what cannot be merged into.** A non-object `mcpServers`, a server named twice,
   unreadable JSON, a non-object root.

## What is said when enrolling stops

Each refusal names its cause, because each sends a person somewhere different.

| Situation | What is said |
|---|---|
| The file names projects | `this file names projects, so it is from before this version. Run 'parley enroll --move' first` |
| The key is held by a stranger | `there is already a server called 'parley' that this did not write. Rename it or remove it first; enrolling would replace it` |
| A name another checkout here holds | `another agent on this machine is already called 'inventory', at /src/stock. Choose another name, or rename that one first.` |
| A different name for an agent already enrolled | `this agent is already called 'inventory' on this machine. Include it under that name, or rename it first.` |
| Two repositories, one name | `agent 'inventory' is also used by agents[0]. Two repositories sharing a name means either may collect the other's mail` |
| Two names, one folder | `workspace is also claimed by agents[0]. One directory cannot be two agents: it has one identity` |
| Not on this machine's own disks | `agents[0]: /home/you/Dropbox/orders is on Dropbox. Parley keeps its work only on this machine's own disks: move it to a local folder.` |
| Forgetting an agent still in a project | `it is still in 'alpha' on this machine. Take it out of each first.` |
