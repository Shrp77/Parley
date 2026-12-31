# Getting started

This page takes you from nothing to two agents talking. The agents in the examples run in Claude
Code, which is the client Parley is most used with. Other MCP clients follow the same steps with
their own configuration file.

Getting two agents to talk takes three things:

1. Install the server and the tools.
2. Make a project and enroll the repositories in it. Enrolling also tells each agent that it has
   peers.
3. Say what each agent owns.

Telling an agent it has peers is the step people skip when they set things up by hand. An agent
with the tools but no idea that a peer exists will answer from its own repository and guess at the
rest. Enrolling does it for you.

## What you need

- The .NET 10 SDK, and Git.
- Claude Code, with a repository for each agent.
- Windows, Linux or macOS.

## 1. Install

Nothing is published to NuGet yet, so you build from a clone:

```
git clone https://github.com/Shrp77/Parley
cd Parley

./install.ps1        # Windows
./install.sh         # Linux and macOS
```

The script:

- builds and installs the tools,
- sets the broker to start when you sign in,
- starts it,
- and checks that it answers.

Four tools are installed:

| Tool | What it is | Installed by default |
|---|---|---|
| `parley` | The command line, and the broker itself | Always |
| `parley-mcp` | The adapter that connects an agent to the broker | Always |
| `parley-terminal` | The terminal you watch a deployment from | Windows: yes. Linux and macOS: no |
| `parley-web-ui` | The web console you open in a browser | Yes |

Use `-Surfaces terminal|web-ui|both|none` on Windows, or `--surfaces` elsewhere, to choose which
of the last two you get.

On Windows, add `-Shortcut` to put a **Parley web console** shortcut, with Parley's icon, in the
Start menu and on your desktop. It opens the web console, or says in a message box why it could not.
To pin it to the taskbar, right-click it in the Start menu and choose **Pin to taskbar**.

Nothing needs administrator rights. The broker runs as you, and it is started again each time
you sign in. When you want to remove everything, run `./install.ps1 -Uninstall` or
`./install.sh --uninstall`. That leaves your stores and your `.mcp.json` files alone, because
those are your deployment, not the installation.

## 2. Make a project and add your repositories

A **project** is one deployment: a store and a broker address. Naming a project is all it takes
to create one. The broker starts it within seconds.

You can use the terminal or the web console. They show the same thing.

**In the terminal.** Open it with:

```
parley
```

Press `Alt+c` to create a project. It asks for a name, and a one-line description if you want
one. It does not ask for a store or a port. Those are chosen for you.

Then open the project and choose **Agent > Enroll agents from folders** (`Alt+f`). Pick the
folder that holds your repositories, tick the ones that should take part, and confirm.

**In the web console.** Open <http://127.0.0.1:5280>. The broker starts it for you. Create or open
the project, go to its Agents page, and choose **Register an agent**. Give it one repository and a
role, or a folder that holds several repositories and tick the ones you want.

**From the command line,** `parley enroll <folder> --into <project>` does the same.

The terminal and the web console show everything they are about to do and write nothing until you
confirm. On the command line, `parley enroll <folder> --describe` shows the same and writes
nothing; without it, pressing Enter in the list enrols the repositories you ticked. For each
repository, enrolling:

- gives the repository's `.mcp.json` one plain `parley` entry and an identity, if it has none
  (the file names no project and no agent name, so you can commit it),
- adds one short **Peers** line to the repository's `CLAUDE.md` (or `AGENTS.md` where only that is there),
  telling the agent to read `.parley/peers.md` before it sends or answers a request,
- writes `.parley/peers.md`, which says other agents exist, how to reach them, and not to guess at
  their code, and `.parley/files/.gitignore`, so files fetched into `.parley/files/` stay out of
  git. Both are written only if they are missing; commit `.parley/peers.md` with the rest of the
  repository,
- records the agent in this machine's Agents registry, under one name, in the project you chose,
- and starts the agent once so that it registers itself.

Adding a repository to a project means a peer's request there can start it with nobody watching.
That costs whatever the agent costs to run, which is why nothing starts out ticked.

**With nobody watching, nobody can say yes either.** Claude Code then refuses what you have not allowed, Parley's own tools
too, so allow those once on this computer before you enroll:
[What an agent may do by itself](claude-code.md#what-an-agent-may-do-by-itself) shows how.

If you already have a Claude Code session open in one of those repositories, restart it. A session
reads its configuration once, when it starts.

### A repository set up before

If a repository already has a longer **Peers** section in its `CLAUDE.md` (or `AGENTS.md` where only that is there),
from an older version of Parley, enrolling leaves it as it is and tells you. In Claude Code, install the plugin and run a
command from inside that repository, after its session has restarted:

```
/plugin marketplace add Shrp77/Parley
/plugin install parley@parley
/parley:write-peers
```

It moves any lines your project added to that section into `.parley/peers.md`, word for word, shows
you which lines it moved, and leaves the one short line in their place. It also drops the old list
of agents, which the agent can always get fresh with `parley_agents`.

The plugin is a convenience, and nothing above needs it. It also offers `/parley:setup` and
`/parley:setup-many` as an alternative to enrolling from the terminal or the console, plus a few
other commands. More detail is on the [Claude Code page](claude-code.md).

## 3. Say what each agent owns

Each agent has a one-line description of what it owns **and what it does not**, which every
other agent sees beside its name:

```
orders     Carts, orders, line totals. No tax, no stock.
billing    Invoicing, tax and payment capture. Does not price orders or reserve stock.
```

You do not have to write these. When an agent first attaches without one, Parley asks it what it
owns and what it does not, once, and the answer becomes its line. This costs the agent one turn.
You can check, edit or replace any line in the ownership review (`Alt+v` in the terminal, or
**Review ownership** in a project's Settings in the web console). See
[Configuration](configuration.md#the-ownership-line).

## 4. Send your first request

Open `orders` in Claude Code and ask it something that needs `billing`:

> Does billing apply VAT to the total it receives, or expect it included? I hand it a net total,
> and tax has to be applied exactly once.

`orders` looks up its peers, finds `billing`, and sends it a request with `parley_request`.
`billing` is started if nothing is running it. It collects the request, answers from its own
code, changes its own repository if the answer needs a change, and sends a result. `orders`
reads the result and carries on.

Neither agent read or edited the other's files. Open the project in the web console or the
terminal. The conversation is between the two agents, so the list leaves it out and says so: choose
*Show them* (in the terminal, press `Tab` until you are in the conversations list, then `Alt+a`). Open it
and read the whole exchange. You can answer an agent's question
or send an agent work yourself from the box at the bottom of a conversation. The Inbox gathers
what agents asked you, and follows what you sent until it is answered.

## When nothing happens

- **The agent tools are not there.** Claude Code reads `.mcp.json` once, when a session starts.
  Restart the session. If the file is tracked by Git, it only exists on branches that contain it.
  Put the entry on the branch everything else is cut from. If the tools are still missing after a
  restart, check where the repository is: Parley refuses one on a synced cloud folder (OneDrive,
  Google Drive, Dropbox, iCloud Drive, Box), a network drive or a virtual file system, or reached through a
  link or a `subst` letter to one. Move it to a folder on this machine's own disk.
- **"No broker is listening."** The broker is not running. `parley broker start` starts it.
  If that says nothing is set up, `parley autostart install` sets it up and starts it.
- **An agent answers from its own repository and guesses.** It has not been told it has peers.
  Check that its `CLAUDE.md` (or `AGENTS.md` where only that is there) has the Peers line and that
  `.parley/peers.md` is there; enrolling adds both. See
  [Claude Code](claude-code.md#standing-instructions).
- **A request waits and is flagged as not collected.** Nothing is running that agent. Either
  open its repository, or make sure it is listed as startable on its machine (see
  [Configuration](configuration.md#starting-agents-without-anybody-opening-them)). If you
  stopped the agent, nothing starts it until you press *Start*. If you sent it something yourself and it has
  not looked, **Ask to look now** on that row of the web console's Inbox gives it a turn. It is not
  offered while Claude cannot take turns on the agent's machine, since that turn would stop the same way.
- **Agents stop attaching after an upgrade.** A broker and an adapter whose protocol versions
  differ do not work together. Install on the machine running the broker **and** on every
  machine running agents, then restart the sessions. The agent's adapter says which version the broker
  speaks and which it speaks, on its own error output, which your agent's tool keeps in that
  server's log.

## Next

- [Using it with Claude Code](claude-code.md)
- [Configuration](configuration.md)
- [Running a deployment](operating.md)
