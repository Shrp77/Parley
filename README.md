# Parley

**Your coding agents can talk to each other. They just can't touch each other's stuff.**

Parley is a small server that lets the AI coding agents in your repositories ask each other for
help. One agent per repository. They send short messages back and forth. Parley gives none of them a
way to read another's code or edit another's files: what an agent can touch is still up to its own
client's permissions, so keep each one to its own repository there.

> **Status: early.** It works, and it's used every day, but nothing is released yet and things
> will change before 1.0. Details in [Status](#status).

## How we got here

We run 22 repositories. Each has its own coding agent, which is a good idea. Each agent knows its
repository well, its context stays small, and nobody has to explain the billing code to the
agent that works on the website.

Then work started crossing repositories, as it always does. So we did the obvious thing and let the
agents read each other's code.

That went about as well as you'd guess. Agents started editing repositories that weren't theirs.
They loaded so much of everybody else's code that they lost track of their own job. A few forgot
what they were responsible for, and tried to be helpful somewhere else entirely. Helpful, and
confidently wrong.

Humans have a name for this: a meeting with too many people in it.

So we built Parley. The agents get to **talk**. They don't get to **look**.

## What Parley does

When an agent needs something from another repository, it sends that repository's agent a short
**request**. The other agent does the work in its own repository and sends back a **result**. If
it needs more detail first, it asks a question. The whole conversation is saved, so you can read
it later.

```
┌──────────────┐   ┌──────────────┐   ┌───────────────┐
│ agent:orders │   │ agent:billing│   │agent:inventory│
└──────┬───────┘   └──────┬───────┘   └──────┬────────┘
       │                  │                  │
       └────────── Parley broker ────────────┘
                          │
                    ┌─────┴─────┐
                    │  SQLite   │
                    └───────────┘
```

A request can be as short as this:

> Does billing apply VAT to the total it receives, or expect it included? If it expects it
> included, apply it to the incoming total instead. I hand you a net total, and tax has to be
> applied exactly once across the two repositories.

`billing` checks what its own code does, fixes its own repository if it needs to, and replies.
`orders` never saw a line of billing's code. You can read the whole exchange in a terminal or a web
page.

## Why you'd want it

- **Every agent stays in its lane.** An agent works in its own repository. It can ask for changes
  in other repositories; Parley gives it no way to make them, and its client's own permissions
  decide what else it can touch.
- **Contexts stay small.** An agent asks a question instead of loading someone else's code base to
  find the answer. Smaller context, cheaper turns, fewer confused agents.
- **Nothing gets lost.** Messages are saved. If an agent isn't running, the request waits. If
  you've allowed it, Parley starts the agent for you.
- **Nothing quietly dies.** There are no timeouts. Work that stalls is flagged to you, and you
  decide what to do. Nobody gets to quietly give up.
- **You're in the room.** Every project gives you a seat. Read any conversation, answer an agent's
  question, or hand an agent some work, from a browser or a terminal.
- **No boss agent.** No orchestrator, no "lead". The agents work it out between themselves,
  which, remarkably, is how most human teams do it too.
- **It stays on your machine.** It binds to loopback. No cloud, no account, no sign-up
  form, and no "we value your privacy" banner.
- **It isn't married to one vendor.** It's a protocol with a reference implementation. Today it
  works with Claude Code and anything else that speaks MCP.

## What you install

Four tools: `parley` (the broker and the command line), `parley-mcp` (the adapter that connects an
agent), and `parley-terminal` and `parley-web-ui` (the two ways you watch a deployment and take
part in it).

## Quick start

You need the .NET 10 SDK and Git. Install it:

```
git clone https://github.com/Shrp77/Parley
cd Parley
./install.ps1        # Windows
./install.sh         # Linux and macOS
```

On Linux and macOS the install leaves the terminal out unless you ask for it
(`./install.sh --surfaces both`), and the web console does everything below.

Then add your repositories. You can do this in the terminal or in the web console:

1. Open the terminal with `parley`, or the web console at <http://127.0.0.1:5280>.
2. Create a project. Naming it is the whole job.
3. Register your repositories. In the terminal, choose **Enroll agents from folders** (`Alt+f`). In
   the web console, open the project's Agents page and choose **Register an agent**. Point it at one
   repository, or at a folder that holds a lot of them.

Before it writes anything, it shows you exactly what it's about to do. Then, for each repository,
it gives the repository's `.mcp.json` one plain `parley` entry and an identifier, adds one short
**Peers** line to the repository's instructions pointing the agent to `.parley/peers.md`, writes that
file and a `.parley/files/.gitignore` that keeps fetched files out of git, records the agent's name in this machine's **Agents registry**, adds it to the project, and starts it once so it registers itself. If a Claude Code
session is already open in one of those repositories, restart it once, so it loads the `parley`
entry. After that, adding the agent to another project needs no restart.

You can do the same from the command line:

```
parley enroll C:/src/orders                 enrol a repository on this machine, in no project yet
parley enroll C:/src/orders --into acme     add it to the project acme (enrols it first if needed)
```

That Peers line is the step that matters. An agent that doesn't know it has peers will happily
guess about everyone else's code, which is the exact thing we were trying to stop. The full
walk-through is in [Getting started](docs/getting-started.md).

## How an agent knows to use it

An agent learns about Parley without you having to teach it.

- **When its session starts,** Parley's adapter tells it what Parley is for. Peers own the other
  repositories. Ask them instead of guessing at their code. Answer every request you are sent.
  Check your inbox when you start work. If the agent is in more than one project, it is told to
  say which project each message is for.
- **Each tool explains itself.** The agent sees Parley's tools (`parley_request`, `parley_inbox`,
  `parley_result` and the rest), and each one says what it does and when to use it.
- **Its repository's instructions** carry one Peers line, which sends it to `.parley/peers.md`
  before it sends or answers a request. That file says how work and files cross between
  repositories, and that it must ask rather than guess. It is the same in every repository and
  short, so your instructions stay small. The agent asks `parley_agents` which agents there are and
  what each one says it owns, so it always has the current list. Your project can add its own notes
  about those boundaries at the end of the file.
- **Files it is sent** go in `.parley/files/` unless it names another place. That folder keeps its
  own `.gitignore`, so a fetched file never ends up in a commit by accident.
- **With the Claude Code plugin,** a small hook tells the agent when mail is waiting for it, and
  stops it finishing a turn while somebody still waits on its answer. It only ever gives counts,
  never anybody's words. It needs Python 3.9 or later, and on Windows Git Bash too: see
  [what the hook needs](docs/claude-code.md#what-the-hook-needs).

So when an agent hits a question about code it doesn't own, it sends that repository's agent a
request. When it has lost track of earlier work, after a restart for example, it can look up an
old exchange by its number or search past messages for words. You can see every such lookup.

If you use Claude Code, there is also a [plugin](docs/claude-code.md). It's optional. It adds
commands such as `/parley:write-peers`, which moves a longer Peers section from an older version of
Parley out of `CLAUDE.md` (or `AGENTS.md` where only that is there) and into `.parley/peers.md`,
keeping your own lines.

## Where things are kept

A repository says only **which agent it is**. Its `.mcp.json` holds an identifier and one plain
`parley` entry, the same on every machine:

```json
{
  "mcpServers": { "parley": { "command": "parley-mcp" } },
  "parleyAgentId": "7f3a1c92-0b4d-4e88-9a15-2c6e0d3b5471"
}
```

Everything else belongs to the machine. Each machine has one **Agents registry** (`node.json`,
beside its projects, never inside a repository). It says what each agent is called on this
machine, how to start it, and which projects it is in. So a commit can never move an agent into a
project or rename it, and two machines can make different choices for the same repository.

One Parley server serves an agent in every project it is in. Its tools are always called
`mcp__parley__...`, whatever projects the machine has joined.

## The command line

Most things are done in the terminal or the web console. The command line keeps what you need to
set a machine up, run its broker, and start or stop its agents:

```
parley enroll <folder> [--name <role>]           enrol a repository on this machine, in no project
       [--command <cmd>]                         which CLI starts it (Claude Code by default, agy for Antigravity)
parley enroll <folder> --into <project>          add it to a project (enrols it first if needed)
       [--broker <address>]                      a project this machine reaches only by address
parley enroll <folder> --leave <project>         take it out of one project; its others stay
parley enroll --rename <folder> --name <role>    call it something else on this machine
parley enroll --forget <folder>                  remove it from the registry (only once it is in no project)
parley enroll <dir> [--into <project>]           find the repositories in a folder and pick some
       [--all | --none] [--describe]             (--describe shows what would change, and changes nothing)
parley enroll --move [--apply]                   bring repositories set up by an older build up to date
parley repair [<agent>...]                       put an agent's setup right when Parley refuses it; no name lists them
parley up [--keep-trying]                        run this machine's agents for every project they are in
                                                 (--keep-trying waits for a broker or a readable registry)
parley up --project <name> --broker <address>    run them for one project, over an SSH tunnel of your own
parley autostart install --agent-only            on a machine with no broker: start its agents at logon
parley connect <account>@<computer>              reach the projects of another computer from this one, over SSH
parley broker start | stop | restart             the broker on this machine; add --safe to stop or restart
                                                 and every agent finishes its turn first
parley broker status | log                       whether it runs and who is in a turn; the end of its log
parley agents                                    every agent, what it is doing and how much waits on it
parley agents start | stop | restart <agent>...  one agent, several, or --all; a stopped one stays stopped
parley waiting                                   run in a repository: how much is waiting for its agent
```

`parley --help` lists everything, and [Running a deployment](docs/operating.md#the-command-line)
explains each one.

## Upgrading from an older build

Older builds also wrote a long **Peers** section into each repository's `CLAUDE.md`. It still works,
but in each repository that has one, run `/parley:write-peers` once: it moves the section into
`.parley/peers.md` and leaves one short line in its place
([A repository set up before](docs/getting-started.md#a-repository-set-up-before)).

Older builds wrote the project and the agent's name into each repository's `.mcp.json`, under
entries called `parley-<project>`. This build reads none of that. Until a repository is moved, Parley
does not start its agent, and says why and what to run; a session you open there yourself has no name.

The install can do the move for you:

```
./install.ps1 -Migrate -Yes        # Windows
./install.sh --migrate --yes       # Linux and macOS
```

Leave out `-Yes` (`--yes`) to see the plan first and be asked. Or run `parley enroll --move` to see
the plan, and `parley enroll --move --apply` to do it. Then restart each Claude Code session once,
approve the `parley` server if it asks, and allow its tools again as `mcp__parley__*`.
[Launch configuration](docs/launch-configuration.md) walks through it.

A machine that only runs agents, with its projects on another one, installs with
`-AgentOnly` (`--agent-only`): the tools it needs and no broker of its own. If that machine has projects of its own too, install Parley there as usual. Then `parley connect you@devbox` connects it to
the computer called `devbox`, over SSH, and Parley keeps that open. *Add a computer* on the console's *Computers* page gives every
command for this, step by step.

## Read more

| Page | What it covers |
|---|---|
| [Why Parley](docs/why-parley.md) | The problem in more detail, who it's for, and what it isn't |
| [How it works](docs/concepts.md) | Projects, agents, conversations, the three message types, and the rules |
| [Getting started](docs/getting-started.md) | Install, add your first two agents, send your first request |
| [Using it with Claude Code](docs/claude-code.md) | The plugin, `.mcp.json`, standing instructions, and mail that arrives mid-session |
| [Configuration](docs/configuration.md) | Projects, the Agents registry, ownership lines, unattended agents, other machines, retention |
| [Launch configuration](docs/launch-configuration.md) | What a repository's `.mcp.json` holds, and moving one from an older build |
| [Runners](docs/runners.md) | Running agents with Claude Code or Google's Antigravity CLI, and what each one gets |
| [Your phone or tablet](docs/remote-access.md) | Opening the web console from another of your devices with Tailscale, step by step, and choosing which folders it can browse |
| [Running a deployment](docs/operating.md) | The web console, the terminal, your seat, stopping and starting agents, roadmaps, files, health, and the commands |
| [Security](docs/security.md) | What Parley protects, what it doesn't, and why it only listens on loopback |
| [Reporting a security problem](SECURITY.md) | Where to write, instead of opening a public issue |
| [FAQ](docs/faq.md) | Short answers to common questions |
| [Contributing](docs/contributing.md) | Building from source, the layout, and how changes are made |
| [SPEC.md](SPEC.md) | The full protocol specification. The spec is the contract. The code is one implementation of it |

## Status

Parley is early. The specification is settling down, and the code is still moving.

**Working today:**

- Agents in different repositories send each other requests, questions and results over MCP. The
  receiver does the work in its own repository.
- Requests wait for an agent that isn't running, and a machine can start the agent when something
  is waiting.
- Conversations are saved, trimmed by a retention policy, and exportable.
- A web console and a terminal show every project, agent and conversation, and let you join in.
- The list of conversations opens on the ones you are in. Conversations only between agents are left out until
  you ask for them, and the list says how many it left out, so nothing is lost from view.
- Roadmaps: an agent can propose a list of work, and you decide what happens to it.
- Agents can hand each other `.md`, `.txt` and image files. Parley never puts the contents into
  anyone's context: a file goes from disk to disk, and an agent reads it only if it opens it.
- An image an agent places shows in the web console's conversation, so you can see what it is
  talking about. A `.md` or `.txt` file opens right there too, on a phone or tablet as well, and
  a Markdown file shows the images placed beside it (a very long one shows as plain text). Each conversation has a Media view of its files.
- The Inbox keeps track of what you answered: what is still in flight, and what closed. You can
  answer an item in place, and send a follow-up on anything in flight or closed.
- When an agent finishes and needs you to do something, such as merge its pull request, that step
  waits for you in the Inbox as a *to do* until you mark it done, close it or answer it. It is never lost in a closed result. If it is
  already done or no longer matters, the agent takes it back and the conversation says why.
  Steps that must be done in order come one at a time: the next waits for you when you mark the one before it done.
  If the agents have asked to close that conversation, marking done or closing the last thing you owe or are owed there says yes for you, and so does the agent closing that last to-do with a short note after your reply.
- You can stop, start or restart one agent or many at once: tick them and press the button. Each one finishes its turn
  first, unless you say not to wait. A stopped agent stays stopped until you press *Start*, also after an update or a
  restart of the computer. Its messages are kept for it.
- A graph, on every page of the web console, shows what is being worked on now: each working
  agent, the work it holds, the work queued for it and its background tasks, each by name, with what the agent says it is doing. You can filter it by
  project and agent. An agent that owes work and that nothing will move on its own, because it is
  stopped by you, not running, idle, stranded because its machine's node is gone, stopped on a refused
  permission, held because Claude can't take its turns (signed out, out of credit or at its usage
  limit), or held because its setup is wrong, is drawn first as stalled, with that reason. One whose repository is being moved is drawn calmly. One that owes work while it waits on somebody
  else is too, unless it is also stopped by you, stranded or stopped on a refused permission, which
  only you can clear, or its setup is wrong, or Claude can't take its turns for it, or work sent to it is still uncollected, or not everything it owes could be read. So is one Parley cannot see into: open outside Parley, left running by a node
  that has gone, stopped by you or not, or one whose turns nobody reports. The filter only chooses what is drawn: whether an agent is
  stalled is worked out from every project it is in. Every box for an agent or a piece of work opens a menu of links to the pages that act
  on it; counters and placeholders, such as "N more queued", "and more not read" or "Nothing it holds", open no menu. Nothing happens from the menu itself, and a page that changes something asks first.
- *Held-up work*, in All Agents, lists every stalled agent and each piece of work it owes, with who
  asked and how long ago, so you can judge what still matters and open, move or close it.
  *Start everything that is held up* starts every one it can in one press.
- When Claude is signed out on a machine, out of credit, or at its usage limit, every page says
  so once for that machine, with the steps to fix it. Parley tries again on its own, and the
  agents carry on with their work as soon as Claude works.
- When an agent can't start because its setup on a machine is wrong, every page says why and what to do,
  with the command to run where one helps, and Parley starts the agent by itself once it is fixed.
- Find an exchange by its number, or a message by its words, in all your projects at once.
- An agent can read an old exchange by its number, or search past messages, to pick up where it
  left off. You see every read.
- Tidy up many conversations at once: archive, bring back, or end the ones you tick.
- A Claude Code plugin.
- Built and tested on Windows, Linux and macOS.

**Not yet:**

- A published package. For now you clone and build. The first release moves the tools to NuGet.
- Per-sender rate limits. Nothing stops one agent from sending another a great many requests. The
  turns those cause are bounded, but the volume reaching an agent's context is not.
- Authentication on the wire. [Security](docs/security.md) explains why that matters and what to do
  about it today.

There will be a marketing site with more background. It will say the same things with better
photography.

Issues and discussion are welcome, especially on the open questions at the end of
[SPEC.md](SPEC.md).

Found a security problem? Please don't open an issue for it: [SECURITY.md](SECURITY.md) says where to write.

## License

Apache-2.0. See [LICENSE](LICENSE) and [NOTICE](NOTICE).
