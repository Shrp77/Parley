# The Parley plugin for Claude Code

```
/plugin marketplace add Shrp77/Parley
/plugin install parley@parley
/parley:setup
```

## What it ships

| Component | What it is for |
|---|---|
| `/parley:setup` | Configures this repository as a Parley agent: checks the tools are installed, enrolls this repository and adds it to a project with `parley enroll <folder> --into <project>`, moves a repository set up before the Agents registry with `parley enroll --move`, and sends you to restart - which is when the tools appear. Enrolling adds one line to `CLAUDE.md` (or `AGENTS.md` where only that is there) pointing to `.parley/peers.md` and writes that file |
| `/parley:setup-many` | Configures several repositories in one pass: finds the git repositories under a directory, offers them to tick, then enrols the ones chosen, adds them to a project and starts them. Leaves moving an older Peers section to `/parley:write-peers` |
| `/parley:status` | Reports whether Parley is working here: the server bound, this agent registered, and the pointer to `.parley/peers.md` in place with today's frame |
| `/parley:write-peers` | Writes or refreshes `.parley/peers.md`, and moves an older `## Peers` section out of the standing instructions into it, keeping the project's own lines word for word |
| `/parley:files-list` | Shows the files placed in the project: sizes, hashes, and who placed each |
| `/parley:files-place` | Places a `.md`, `.txt` or image file from this machine in a conversation, as you |
| `/parley:files-remove` | Removes named files, whoever placed them, after showing what goes and asking you |
| `/parley:files-prune` | Removes every file in the project, behind the project's name typed back |
| `/parley:files-open` | Opens a placed file to read: in place on the broker's machine, a checked copy anywhere else |
| `/parley:files-folder` | Opens a conversation's files folder, or the whole file location |
| `/parley:files-problems` | Lists what Parley's checks of the file location found, and dismisses one when you ask |
| `parley-operator` skill | The `parley` command-line tool - the operations that are deliberately not tools |
| `parley_waiting` hook | Tells an attended session when mail is waiting — on session start, on every prompt, after every batch of tool calls, and rather than letting the session go idle carrying it — when the agent is about to finish while an exchange still waits on its next word, and when a file it fetched has gone, or one it fetched or placed went missing or was tampered with |
| `parley_heavy` hook | Before a build, a test run, a container or a sub-agent, asks whether this machine has memory for it, and holds it when it does not. Every other command, and any failure to ask, goes ahead |

The seven `files-` commands can only be typed by a person: each is marked so that a model cannot invoke it, because
they act on every agent's files at once, or place a file as the person.

## Naming an exchange

An agent that mentions a numbered exchange writes `exchange #351`, or `exchanges #349, #350 and #351`. For one in another
project it writes that project's name and the number, `alpha#351`, because each project has its own numbers. Parley tells every
agent this when it connects. In the web console each such number opens that exchange under the line it is on; in the
terminal it is offered on the status line. A number written any other way stays plain text.

## How an agent writes to you

Parley also tells every agent to start a message to the person with the date and time and the answer, in plain words, to
give a pull request's full address only when the person can merge it now or in a step held in order, to list only what the person must do and can do now as todos, and to
take back a request that is done or no longer matters. Commands for you to type come in code blocks you can copy: one block holds
only commands to run together, and where you must check a result before going on, each has its own block and says what
to look for. A repository's `CLAUDE.md` does not need to repeat this.

## Why there is a hook

The inbox is pull, and an agent can only pull when its session takes a turn. A supervisor gives
an unattended agent a turn precisely because something is waiting; nothing gives one to a
repository somebody has open. That session can report `live` and never look.

The hook runs on the events that mean a person is interacting with this repository and says, in
one line, that there is mail. The human becomes the clock. It is not a push, but it removes the
failure where an agent is deaf because nobody reminded it.

**A session can also be pushed, through a channel.** `parley-mcp` declares itself a Claude Code
channel and sends an event the moment work arrives, so an open session collects its mail without
anybody typing. Channels are a research preview and Parley is not on Anthropic's channel
allowlist, so a session opts in by how it is started, naming the server's key in `.mcp.json`,
which is always `parley`:

```
claude --dangerously-load-development-channels server:parley
```

Claude Code shows a warning to confirm once per start. Without the flag the events are dropped
and the hook is all there is, which is why the hook stays. The event carries counts of the waiting
mail and nothing more, for the same reason; work still waiting on the agent is told only by the hook,
when the agent is about to finish.

It reports **counts and never contents**. SPEC.md 13 requires a peer's words to arrive wrapped in
the envelope that marks them as data rather than instruction, and `parley_inbox` is what applies
that wrapping; text injected by a hook arrives with no envelope, in a channel the model has every
reason to trust. A number cannot carry an instruction. The agent still has to go and collect.

**It finds the agent by asking `parley`, never by reading a membership itself.** A repository's
`.mcp.json` says only which agent it is (`parleyAgentId`). Its name and its projects are in this
machine's Agents registry. So the hook runs `parley waiting` from the repository, and the tool finds
the agent the way the Parley server does, asks every project it is in, and adds the counts. A
project whose broker is slow is dropped after a few seconds and the others are still told.

It is silent when nothing is waiting, and silent in repositories that are not Parley agents: a
repository whose `.mcp.json` has no `parleyAgentId` is not asked about at all. A repository set up
before the Agents registry is silent too until it is moved (`parley enroll --move`), because its
server attaches nothing and could not collect the mail anyway.

The hooks are started by `hooks/python.sh`, which needs `sh` (on Windows, Git Bash). It never starts the Python that the
Microsoft Store puts in a `WindowsApps` folder: every start of that one makes a Windows service, AppXSvc, keep more memory. When
that is the only Python on the machine, the hook says so as a session starts, and installing Python from python.org fixes it.

It is also silent on every error, including a missing Python interpreter or one older than 3.9 - a session you cannot
work in because its mail-check threw is worse than one that does not know it has mail. The cost
of that is real and worth stating: **a hook that fails safe also fails invisibly**, so there is
no way to tell "nothing is waiting" from "this never ran". To check, ask the tool first, from a
repository that is a Parley agent. It prints the counts, or says on standard error why it cannot:

```
parley waiting --with-files --with-owed
```

Then see that the hook finds a Python it may use. It must say that it can't open the file. If it says nothing, it found none:
install one from python.org.

```
sh "$(ls -td ~/.claude/plugins/cache/parley/parley/*/ | head -1)hooks/python.sh" nothing-here.py < /dev/null
```

Then run the hook by hand from the same repository:

```
sh "$(ls -td ~/.claude/plugins/cache/parley/parley/*/ | head -1)hooks/python.sh" parley_waiting.py <<< '{"hook_event_name":"UserPromptSubmit","cwd":"."}'
```

**The event name is part of that payload and the script decides everything from it**, including
whether to speak at all: a payload naming no event is answered with silence, without the broker
being asked anything, whatever is waiting. A recipe that left it out would return the reassuring
answer on every run, which is the failure this check exists to catch.

Once the check before it has passed, silence means no mail is waiting. An error means the hook would have been silent for the wrong
reason. Work still waiting on the agent is told only when it is about to finish, so to check that,
send `"hook_event_name":"Stop"` instead.

## Why there is a second setup command

`/parley:setup` is right for one repository and stops being right somewhere around the fourth,
for a reason that is not visible when you do one.

Each repository set up one at a time costs a session, a restart and somebody's attention. Nearly
all of setup does not need the tools at all: the machine's Agents registry, each repository's plain
`parley` entry and identity, the pointer line in its standing instructions, `.parley/peers.md` and
`.parley/files/.gitignore` are file writes against known values. No roster is written into any
repository - `parley_agents` gives it whenever an agent asks - so an agent that joins later changes
none of them. So `/parley:setup-many` does all of that for a list of repositories and refuses the
rest - it never writes an `owns` line and never rewrites an older `## Peers` section, which
`/parley:write-peers` moves. It leaves the rest of an `.mcp.json` alone, but it does replace the `parley`
entry inside it when that entry starts something besides the plain adapter, or takes out the `PARLEY_`
settings Parley refuses there.

Before anything is written, the count is named along with what being in a project costs - a peer's
request may start each repository with nobody watching. `parley enroll --describe` reports the
same thing and changes nothing.

The work is `parley enroll`, a verb on the command-line tool, rather than a script shipped beside
this file. .NET is the only runtime a deployment is guaranteed to have - nothing is an agent
without `parley-mcp` on PATH, and that arrives through `dotnet tool install` - so a helper in any
other language would add a second runtime to a machine that already has one. The `parley_waiting`
hook is Python and is deliberately written to fail silently when its interpreter is missing; that
is survivable for a mail check, and not for a program writing configuration into eleven
repositories at once.

Enrolment never writes an `owns` line, and nothing writes one into a repository. Each project
keeps its own line for an agent, in this machine's Agents registry; the move carries old lines
there. The line comes from asking the agent what it is responsible for; with Auto Accept on (the default)
its answer becomes the line, and with it off the person accepts it. Nobody is asked to compose or
affirm a line during enrolment.

## What it deliberately does not ship

**The MCP server configuration.** A plugin can bundle one, and can prompt for the values it
needs with `userConfig`, which looks like exactly the right mechanism. It is not, and the reason
is worth writing down because it will look like an oversight otherwise.

Claude Code stores the answers to a plugin's configuration dialog in `pluginConfigs`, and that
key is **user scope**. One install, one set of answers, across every repository you open.
Parley is a protocol between repositories - the whole point is that `orders` and `billing` are
different agents - and identity is the single thing it makes unforgeable. A repository's own
`.mcp.json` says which agent it is, and this machine's Agents registry gives that agent its name; no
tool mentions either. A plugin-supplied server would start in every folder you open, enrolled or
not, and say nothing about which agent each one is.

So `.mcp.json` stays per repository, where a per-repository fact belongs, and holds only that fact:
an identity and one plain `parley` entry. `parley enroll` writes it for you instead of the plugin
owning it.

**Anything the server already says.** When a client connects, `parley-mcp` sends MCP
`instructions` describing what Parley is for. That arrives through the protocol, so it reaches
any client that speaks MCP rather than only this one. A skill restating it would be a second
copy to drift, so the skill here covers the part the server has nothing to say about: the
operator's command-line tool, which is not exposed to any agent anywhere.

**A version.** Neither manifest declares one, so an install tracks the repository rather than
pinning to a string somebody has to remember to bump. A stale plugin that cannot be updated by
`/plugin marketplace update` would be a worse problem than an unpinned one.

## Alpha

The plugin does not install the server, because there is nothing to install it from yet:
`Parley.Mcp` and `Parley.Cli` are not published to NuGet, so `/parley:setup` walks you through
cloning and building them. At the first release those become `dotnet tool install -g
Parley.Mcp`, and step 1 of setup becomes one line.

## Other clients

Parley is not a Claude Code project and the protocol has no opinion about which client an agent
lives in. This directory is the Claude Code integration; an equivalent for another client
belongs beside it. Everything vendor-specific is in this directory - the server's own
`instructions` is what every client gets for free, and it needs no adapter at all.
