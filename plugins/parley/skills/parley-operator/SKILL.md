---
name: parley-operator
description: Run the Parley commands a person uses on a deployment - list registered agents, start, stop or restart them, see open conversations, check waiting mail, manage shared files, enroll repositories, and set up the broker - and point the person to the terminal or web UI for everything else (reading a whole conversation, retiring, reinstating or purging an agent, closing a conversation, pruning, and the health reports). Use when someone asks who is registered with Parley, what was said in a discussion, or to close, withdraw or clean up.
when_to_use: The user asks who is registered with Parley, to start, stop or restart an agent, what two agents said to each other, to remove or restore an agent, to close a discussion its participants have not closed, to apply the retention policy now, or what needs their attention in a deployment.
---

# The Parley operator commands

`parley` is a tool for a person. It is installed by a person and **never given to an agent**.
Some of what it does acts on other agents' work: reading a whole discussion, withdrawing a
registration, closing a discussion over its participants' votes, deleting message text.

These are not agent tools and cannot become tools by accident. `parley-mcp`, the server an MCP
client launches, does not have them compiled into it. A test checks that against the real binary.

## Most operator actions are on a screen

Three acts on an agent can be undone, and are on the command line: `parley agents start`, `stop` and
`restart`. A fourth, `start-anyway`, lets one go that waits for memory. The person types them in a window of their own; an agent Parley started is
refused them. The other actions that change agents' work are not there. A person does them in
one of two places:

- **The terminal.** Type `parley` (or `parley terminal`, the same thing spelled out). It needs a
  real terminal, not a script.
- **The web UI.** The broker serves it, on `127.0.0.1:5280` by default; `parley web-ui --open` opens that in a browser. `parley web-ui` alone starts a second one by hand.

The command line refuses the other verbs. Each one exits with code 64, says it is not a command, and
names the terminal. **Do not try to run them.** Tell the person where the action is, and
let them do it.

In the terminal, every action is **Alt and a letter**. **F10** opens the menu bar, which lists
every action with its key. **F3** opens a project's configuration (Auto Accept and the like).

| What the person wants | Terminal | Web UI |
|---|---|---|
| Read a whole conversation | Open it from a project's conversations list; with the cursor in that list, Alt+a lists the ones only between agents too. Alt+c copies all of it to the clipboard; Alt+m copies one message. | The conversation's page, from the project's *Conversations* page; *Show agent-to-agent* or *Show them* there lists the ones only between agents. Export, Export TXT, then Download saves it as a file, in the time zone chosen there. |
| Close a conversation its participants have not closed | Conversations list (Alt+a there shows the ones only between agents, for this and the rows below), Alt+f (*Close this conversation now*). It asks for a reason, and each participant holding work is told. | Health page, "close it" beside the flag; or tick it on the project's Conversations page and choose *End selected…*. |
| Start a new conversation from one you are reading | In the conversation, Alt+b, on the message under the cursor. | *Spin off* behind the message's *i* button, or in *Details*. |
| Move entries to another conversation | In the conversation, Alt+v. It lists everything that would go first. | *Move entries* in *Details*, then tick them; or *Move* behind a message's *i* button, which starts with that entry ticked. |
| Go to a linked conversation | In the conversation, Alt+l. | The links in *Details*. |
| Archive or unarchive a conversation | Conversations list, Alt+h. | The project's *Conversations* page: *Archive* or *Bring back* beside each conversation. |
| Archive, bring back or end many conversations at once | One at a time only. | The project's *Conversations* page: tick them, then *Archive selected*, *Bring back selected* or *End selected…* (which asks for a reason and `end` typed back). *Archive all closed* needs no ticks and files every conversation in the project with no tag, ended or only quiet. One an agent is working on is left, and the page says so. |
| Destroy a conversation | Conversations list, Alt+d. It takes the conversation's identifier typed back. | The project's *Conversations* page: *Destroy…* beside each conversation, which takes the identifier typed back. |
| Retire or purge an agent | Agents list, Alt+r (*Remove this agent*). It describes the agent, offers keeping it first, and takes the agent's name typed back. | The agent's page: Retire, Purge. |
| Reinstate a retired agent | Agents list, Alt+i. | The agent's page: Reinstate. |
| Move an agent's repository | Agents list, Enter on its row, then *Move this repository*. Parley stops the agent in every project and says when the folder is safe to move; the person moves it, then runs `parley enroll .` in the new folder, and the move ends by itself. Alt+l opens its steps, where it can be cancelled. `parley agents` says whether the folder may be moved yet. | The agent's page: *Move this repository*. |
| Bring back an agent whose folder is not where it was | Nothing is retired and its work waits. Moved: run `parley enroll .` in the folder where it is now, and the agent starts there by itself. On a drive that is off: connect the drive. Deleted on purpose: retire the agent in each project. Alt+l on the agents pane, or `parley agents`, gives these steps. | *What to do* on the banner. |
| See or change what an agent is responsible for, or have it say it again | Agents list, Alt+n. | The agent's page: *What this agent is responsible for*. |
| Start an agent | `parley agents start <agent>` on the command line, or Agents list, Enter on its row, then *Start* in its menu. One that has never run has no menu: press Space on its name in a conversation's Room pane, or Alt+u in the Agents list, which starts every agent that has never registered. | The agent's page: *Start*. |
| Stop an agent, or restart a running one | `parley agents stop <agent>` or `restart` on the command line, or Agents list, Enter on its row, then *Stop* or *Restart*; Space ticks several first. Its node waits for the current turn, however long it takes, unless *Let agents finish first* is turned off in the question, which the command line does not offer. A stopped agent stays stopped until the person starts it, also after an update or a reboot. What it owes stays owed and its messages are kept. One whose repository was moved needs neither, once `parley enroll .` has been run in the new folder: it finishes its turn and its background work, and its node starts it in the new folder by itself. One that keeps something running for good, such as a server, needs a restart. | The agent's page: *Stop* or *Restart*. For several, tick them on *All Agents* or a project's *Agents* page and use the bar. *Stop now* and *Let them carry on* are in the notice above the list while they finish. The graph's menu on the agent offers *Stop* and *Restart* too, where its state across every project allows. |
| See every agent holding up work, and act on it | Not listed in the terminal; Agents list, Alt+h starts everything that is held up, in every project, and says what became of each. When Claude is signed out, out of credit or at its usage limit on a machine, a line above the agents says so and Alt+l gives the steps. The same line says when an agent's setup is wrong, with what to do on its machine, usually `parley repair <agent>`; `parley agents` says it too. | All Agents, *Held-up work*: each stalled agent with each exchange it owes, offering its conversation, moving it, closing its conversation, *Close without answering* on a request you sent, and *Start it* on the agent; an agent Claude cannot work for offers *Sign in again* (or *What to do*, *Details*) instead, which opens the banner's steps, and so does one whose setup is wrong. *Start everything that is held up*, at the top, lists what it would start and starts it on one press. Every page shows one banner for each machine and reason when Claude cannot work there. On the graph, an exchange's menu offers *Open at this exchange*, *Move to another conversation* and *Spin off a new conversation*; closing its conversation and *Close without answering* are on Held-up work only. An agent's graph menu offers its page, a request, Start, Stop and Restart where allowed, what it is responsible for and its conversations. |
| See what an agent is doing in the background | Agents list: the row names the first task and how many more; Alt+b lists them all. | The agent's page: *Background work*, twenty to a page. The graph shows up to five beside the agent. |
| Start stopped agents again | `parley agents start <agent>`, or `--all` for every one. In the Agents list the line at the bottom says who is stopped; Enter on a stopped agent's row has *Start*, and *Tick the stopped agents* when there are several. | *Tick them* in the notice above the agents, then *Start*. A conversation with a stopped agent has *Start* beside its message box. |
| End an agent left running by a node that is gone | Agents list, Enter on its row, then *Kill process of*. | The agent's page: *Kill process*. |
| Apply the retention policy now | Projects list, Alt+p. | Health page, "Apply the retention policy now". |
| What agents asked the person, what the person sent that is still in flight, and what closed lately | Alt+i, from a conversations list or in a conversation's room: *Waiting on you*, *In flight*, *Closed*. Alt+u on a row sends a follow-up. | The *Inbox*, with the same three views, one box to answer each item waiting on you, a follow-up box on each in-flight or closed row (not the facilitator's), and *Ask to look now* on an in-flight row, except one whose agent Claude cannot take turns for. |
| Mark done what an agent's Result handed the person to do (shown as *to do* under *Waiting on you*) | Alt+d in the conversation's transcript, or on the row in the Inbox (Alt+i). It sends the agent a *done* Result, "Done.", as the person; when it is the last thing the person owes or is owed in a conversation whose agents asked to close it, it is also the person's yes. Alt+t closes it without an answer instead, with the same yes. Where steps come after it, *Next* and *Then* under it, marking it done goes on to the next one, which then waits on the person, and closing it ends all the rest; its agent is told which. If the person replies on it instead, the agent may close it with a short note (*Closed by* the agent), which is the same yes. While it waits on the person the agent may take it back with a reason (*Withdrawn by* the agent), which is no yes. | *Mark done* or *Close* on the to-do, in the Inbox or in its conversation. |
| What needs a person, and what the work came to | Alt+y (Health), from the projects list or a conversations list. It shows flags, who waits on whom, results, size refusals and clarifications. | The project's Health page. |
| Decide a roadmap an agent proposed | F4, or the project's *Proposed roadmaps* pane, Enter on one. Edit it, confirm it, or decline it. | The project's *Roadmaps* page lists the proposals waiting, each with its own page. |
| Read a roadmap, see what is next, start an item | The project's *Roadmaps* pane, Enter. Alt+n goes to the next item; Enter on an item opens its conversation with its words in the box, and nothing is sent until the person sends it. Alt+e edits the roadmap. In an item's conversation, Alt+o in the transcript goes back to its roadmap. | The roadmap's page. Each item opens its conversation in place; an item's conversation page links back to it. |
| Create or remove a project | Projects list, Alt+c to create, Alt+r to remove. Destroying takes the project's name typed back. | The projects page: *Create a project*. Removing or renaming one is the terminal's; a rename is removing it and naming the new one, then enrolling its repositories again. |

## The boundary

Point the person to these when they ask for them. Do not suggest them as a way around the
protocol.

- **A roadmap is the person's.** An agent can only propose one, and work on an item reaches an
  agent as a request the person sends. Do not offer to confirm, edit or start one on their behalf.
- **Closing a conversation** ends one the participants have not agreed to end. It is not a way
  past something an agent is waiting on. If a request is blocked on an answer, the answer is to
  give it.
- **Reading a whole conversation** shows every message, across agents. That is exactly the context
  Parley keeps apart. It is for a person reading back a decision, not for handing one agent
  another's reasoning. Do not paste a transcript into an agent's session as a shortcut for asking
  it.
- **Retiring** stops an agent's server from starting at all. It is a withdrawal, not a mute.
- **Purging** deletes the agent and every conversation it took part in: every message, exchange and
  file in them, including the other agents' side of those conversations. It frees the name and
  cannot be undone. The person is told what was deleted, table by table. Retiring keeps all of
  that, so retire when the record matters, which is almost always. Purge only when the record
  itself is what should go: a mistyped name, a repository somebody opened once. The person seat
  cannot be purged.

None of this is a rule a tool enforces. It is the reason these actions are kept away from agents.
No agent has authority over another, and these are how a **person** steps in.

## What the command line still does

```
parley serve                          run the broker: the one process that opens the stores
parley serve --project <name>         one project alone: testing only
parley serve --with-node              and this machine's node in the same process
parley autostart install              start the broker whenever you log in, serving every project
                                      on this machine
parley autostart remove               stop doing that
parley autostart status               say whether it is set up, and what it serves
parley broker start                   start the broker that entry runs
parley broker stop [--safe]           stop it, and the web UI with it. Always use --safe unless the
                                      person says not to wait: without it, whoever is working is
                                      cut off, and run by an agent it does not ask first
parley broker restart [--safe]        stop it and start it again. Always use --safe here too: it lets
                                      every agent finish its turn first. The person's to run: an agent Parley started is
                                      refused, because the broker is what holds it
parley broker status                  whether it runs, its version, which projects answer, and who
                                      is in a turn
parley broker log [--lines <count>]   the last lines of its log
parley agents                         every agent in this machine's projects: what it is doing, how many
                                      exchanges wait on its next word, and its projects
parley agents start <agent>...        also stop and restart; --all for every agent. A stop waits for the
                                      turn and lasts until a start. The person's to run: an agent Parley
                                      started may only list
parley agents start-anyway <agent>... let one go that waits because its machine is short of memory
parley up                             run this machine's node, so its agents can be started
parley web-ui --open [<url>]          open the web UI the broker serves in a browser
                                      (answered by the broker's own tool; it starts nothing)
parley web-ui                         run the web UI on its own, when the broker does not
                                      (its own tool: parley-web-ui, installed separately)
parley                                the terminal; needs a real one
                                      (its own tool: parley-terminal, installed separately;
                                      parley terminal is the same thing, spelled out)

parley project list                   what this machine is configured for
                                      (creating one is in the terminal or the web UI; changing
                                      and removing one are in the terminal)
parley use [<name>] [--shell <name>]  the project this terminal's commands act on (--clear to stop)

parley enroll <folder> [--name <role>]           enrol one repository on this machine, in no project
parley enroll <folder> --into <project>          add it to a project (enrolling it first if need be),
              [--broker <address>]               and start it once there; --broker for a project this
                                                 machine reaches only by address
parley enroll <folder> --leave <project>         take this machine's agent out of one project
parley enroll --rename <folder> --name <role>    give it a new name here, from its next start
parley enroll --forget <folder>                  remove it from this machine's registry; refused while
                                                 it is in a project
parley enroll <dir> [--into <project>]           find the repositories under a directory and tick the
              [--all | --none] [--describe]      ones to enrol; --describe changes nothing
parley enroll --move [--apply]                   move repositories set up before the Agents registry:
                                                 the plan, and with --apply, doing it
parley enroll <folder> --move [--name <role>] [--apply]   the same for one repository
parley repair [<agent>...]                       put an agent's setup right when Parley refuses it
                                                 (`notenrolled`), by its name, and start it unless
                                                 the person stopped it; with no
                                                 name, choose from a list. The person runs this

parley up [--keep-trying]             this machine's node: with no project named, one process that
                                      joins every project this machine's agents are in
parley autostart install --agent-only  on a machine with agents and no broker: start that node at logon
parley connect <account>@<computer>   reach the projects of another computer from this one, over SSH.
                                      The person runs this in a terminal: SSH asks for a password there
parley connect --list                 the computers this one connects to, and those given access here
parley connect --remove <computer>    end that, on either of the two. The person's to decide
                                      On the one that gave access, an open connection stays until it restarts

parley registry                       every registered agent, with its workspace
parley open                           conversations with an exchange still open, and who is in
                                      them; what stopping the broker would interrupt
parley waiting <agent|role> [--with-files] [--with-owed]   how many messages and polls await an agent; --with-files adds its file notices, --with-owed the open exchanges waiting on its next word
parley waiting [--with-files] [--with-owed]   the same for the agent this repository is, added across every project it is in here; --project asks one
parley files list [--conversation <id>] [--full]  the files placed: size, sha256, who placed each
parley files place <path> --conversation <id> [--name <name>]  place a .md, .txt or image file from here, as the person
parley files remove <name>... [--conversation <id>] [--yes]  remove files whoever placed them; describes them and asks
parley files prune [--yes-remove-every-file]  REMOVE every file; asks for the project's name
parley files open <name>... [--conversation <id>]  open files to read: in place on the broker's machine, a checked copy elsewhere
parley files folder [--conversation <id>] open a conversation's folder, or say where it is
parley files problems [--all]         what checks of the location found: files changed on disk and moved to quarantine, and entries it could not read, move or delete
parley files dismiss <id>             take a problem off the list; deletes nothing on disk
parley --help                         the same list, on stdout, exiting zero
```

`files place`, `files remove` and `files prune` act as the person. Run them only when the person asks for that file,
or those files, themselves, never because an agent asked for it: an agent places its own files with
`parley_file_place`, which refuses what is outside its repository, and a placement as the person reaches every agent in
the project.

`registry` is the whole roster, including the folder each agent works in. The roster agents see
leaves that out on purpose. It is how you tell two similar names apart, and how you find the
repository behind a name.

`open` lists conversations with work still open, and who is in them. It shows identifiers and
names, not message text. To read what was said, the person opens the conversation in the terminal
or the web UI.

## The broker

Every command except `serve`, `autostart`, `broker`, `agents`, `project`, `use`, `enroll`, `terminal` and `web-ui` is a
client (`enroll` asks each project's broker only when it writes). One process owns the store and
everything else connects to it:

```
parley --broker <host:port> <command>
```

`--broker` defaults to `PARLEY_BROKER`, and then to the project's own broker. Most of the time
nothing needs setting. If nothing is listening, every command says so and says how to start one.
**That is a broker nobody started, not a mistake in what you typed.**

## Projects

A machine can run several Parley deployments at once. Each is a *project*, with its own store, its
own port and its own agents, and none can see the others. Nothing about a project crosses the wire,
and the same agent name may appear in two projects without either knowing.

A project is created in the terminal or the web UI. Naming it is the whole of it: its store and its port are
derived and claimed for you. After that, commands find it by name:

```
parley
parley --project orders registry
```

A command acts on the project `--project` names. Failing that, on the terminal's choice, which
`parley use <name>` prints the line to set. Failing that, on the project this machine includes the
repository it runs in in, when there is exactly one. That comes from this machine's Agents
registry: a repository's `.mcp.json` names no project. Failing that, on the only project. With several and nothing choosing, **every command refuses and lists
them**, because picking silently would act on a deployment nobody asked for. `parley agents` and `parley broker` are
about every project on the machine and take none. On such a machine,
each command says on standard error which project it acted on, and why.

**Creating a project is done in the terminal or the web UI, and changing or removing one in the
terminal, never on the command line.**
`parley project list` stays, because it reads and changes nothing.

Removing a project **deletes nothing**: not the store, not any machine's Agents registry.
Destroying is a separate act. It waits for the broker to stop, deletes the store, and lists the
repositories that were agents in it. It takes the project's own name typed back.

## Enrolling

`enroll` is a person's command, not an agent's, because it decides what an agent *is* on this
machine. It works in two steps:

- **Enrolling** puts a repository in this machine's Agents registry (`node.json`) under one name.
  It names no project. The repository's `.mcp.json` gets only its identity (`parleyAgentId`) and
  one plain `parley` entry. The file is written only when something in it needs fixing (no
  `parley` entry, no identity, an entry that runs something besides the plain adapter, or
  refused `PARLEY_` settings).
- **Including** adds an enrolled repository to a project, with `--into <project>`. It asks for
  nothing the registry already holds, and starts the agent once so that it registers there.
  `--leave <project>` takes it out of one project and leaves the others alone.

Given a folder of repositories instead of one, it offers them in a picker. The terminal does the
same from inside a project, as *Enroll agents from folders* (Alt+f in the agents list), and Alt+a
adds one repository from the registry. The name is unique on this machine; `--rename` changes it
from the agent's next start. Nothing about a name, a project, a broker or an ownership line is
ever written into a repository. Enrolling the same repository on another machine or into another
project changes nothing else in it, except that `.parley/peers.md` and `.parley/files/.gitignore`
are written if they are missing, and a line pointing to `.parley/peers.md` is added to its
instructions file (`CLAUDE.md`, or `AGENTS.md` where only that is there) if it has no Peers section.

**A repository set up before the Agents registry** has `.mcp.json` entries named
`parley-<project>`. Its Parley server attaches nothing until it is moved: `parley enroll --move`
shows the plan, `--apply` does it, keeping each agent's name, projects and lines. The move lists the
Claude Code settings the person must change (tool permissions become `mcp__parley__*`, and
`enabledMcpjsonServers` must name `parley`), and never edits them.

**Enrolling a repository into a project is the consent to start it.** It can then be started by a
peer's request in that project with nobody watching, which spends whatever that agent costs to run.
The command says so and names the count before it configures anything.

**It never writes an `owns` line, and never rewrites an older `## Peers` section.** The agent is
asked what it owns once it is running. Enrolling gives the standing instructions one line pointing
to `.parley/peers.md`, and writes that file and `.parley/files/.gitignore` when they are missing; no
roster is written anywhere. A repository with an older section is named, and `/parley:write-peers`,
run in that repository's session, moves its project's lines to `.parley/peers.md`.

## Starting the broker at logon

`autostart` stops "nothing works until somebody runs `parley serve`" being something a person has
to remember. It installs a scheduled task on Windows, a systemd user unit on Linux, or a launch
agent on macOS.

**None of them needs administrator rights.** They are user-level. What genuinely needs privilege
is a task that runs elevated or as SYSTEM, and a broker needs neither.

**The cost is that the broker starts at logon and stops at logout.** That is right for a machine
somebody works at. A server that must answer with nobody signed in needs a real service, which
does need privilege.

**`parley autostart install` serves every project.** One process runs each project's broker, and
this machine's node in each of them. It starts a project named later within seconds. `parley
autostart status` says what is installed. `--project` narrows it to one project, for testing.

**A machine with agents and no broker of its own** uses `parley autostart install --agent-only`. It
starts this machine's node at logon, as `parley up --keep-trying`, joining every project its agents
are in. `parley autostart remove --agent-only` takes that entry away.

## serve and up

`serve` and `up` are the two commands that do not return.

`serve` is the broker. It opens each project's store, migrates it, and serves every agent and node
in that project. Nothing else opens a store, and **no option anywhere names one**: a project's store
is `parley.db` inside its own folder.

`up` is this machine's node. It tells each broker the machine is here, which makes the agents on it
startable, and starts one when a request arrives for it. What it can start comes from `node.json`.
There is **one per machine**, in the same folder as the projects. With no project named, `up` joins
every project this machine's agents are in, each at its own broker, as one process; a repository in
two projects is still one agent process. `--keep-trying` waits for a broker it cannot reach yet, and for
a `node.json` it cannot read; without it, an unreadable `node.json` stops `up` at the start, naming the file.
`PARLEY_NODE_CONFIG` or `--node-config` names a different file. Enrolling writes its entries, so a
person rarely edits it. Ctrl+C stops the node and every agent it started.

**It spends money while nobody is watching.** That is the whole feature and also the whole risk:
each turn is a real agent session on the person's account. Do not start it because it seems
useful. Start it when the person asks.

## Retention

Pruning brings the next retention pass forward. It does not set the policy. The broker applies it on every
retention pass, using `PARLEY_RETENTION_IDLE_HOURS` and `PARLEY_RETENTION_MAX_AGE_HOURS` from the
environment the broker was started with: three days idle and thirty days maximum age if unset.
A conversation that was closed waits out the same idle period as one that went quiet.

**It removes text permanently.** If a discussion is worth keeping, the person should save it first
(Alt+c in the terminal, or Export, Export TXT, then Download, in the web UI). That copy is a file they own,
and it is the only one that outlives the policy.

A floor bounds it the other way, and is not configurable. Nothing on an exchange that is still
open is deleted on a schedule. A message nobody has collected yet, and the request a result nobody
has collected yet carries back, are kept until they pass the age cap (thirty days unless the broker
is set otherwise), and then removed with the rest. Pruning says which numbers it applied.

## The health reports

The Health view (Alt+y in the terminal, the Health page in the web UI) is where a person reads what
a deployment did. None of it changes anything.

- **Flags** are what needs a person *now*. Nothing in Parley times out, so work that has stopped is
  not closed for you. It is flagged: a message not collected past its threshold, an open exchange
  nobody has touched for too long, work owed by a retired agent, or a conversation waiting only on
  a participant saying it is finished. The remedies are starting the agent, answering what it is
  waiting on, or closing the conversation with a reason.
- **Results** say what each request came to: done, answered, acknowledged, or blocked, and on
  what (`missing_information`, `conflict` or `permission`). A blocker is not an agent behaving
  badly. It is the protocol handing a person the one thing no agent could settle. Read the blocked
  ones first.
- **Size refusals** are the evidence for the message size cap: how often a message was refused for
  length, the worst case and the average. No refused text is kept, only its length. If somebody
  wants the cap raised, this is what the argument should be made from.
- **Clarifications** show how deep clarification goes and how often an exchange reached its limit.
  There is no cap, and nothing sets one. Should one ever be set, read it beside the numbers, because a
  cap hides its own evidence: depths pile up at whatever limit was in force.

## Reporting back

Summarise what a command printed. Do not paste a whole transcript into the session unless the
person asks for it. When the person needs to act on a screen, say exactly where: the terminal's
key, or the web UI's page.
