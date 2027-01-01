# Configuration

This page covers projects, the launch configuration, ownership lines, starting agents without
anybody opening them, reaching a broker from another machine, and retention.

## Projects

A **project** is one deployment: a store and the address its broker listens on. One `parley`
process serves every project the machine names, each on its own store and port.

- **Naming a project creates it.** Do this on the terminal's first screen (`parley`, then
  `Alt+c`) or on the web console's projects page. It asks for a name and an optional description. The store and the port are not
  asked for. The store is `parley.db` in a folder named after the project, and the port is
  chosen from the range 19100 to 19355 when the project is named.
- **The projects folder.** Each project is a folder under your own configuration directory. Run
  `parley project list` to see where it is and which brokers are answering. `--config`, or
  `PARLEY_CONFIG`, names a different folder. Use that for a test setup or a second account, not
  to give one repository its own project.
- **Removing a project forgets it and deletes nothing.** Not the store, and not any repository's
  `.mcp.json`. The screen says so every time. Destroying one is the deliberate version.
  It stops the broker, deletes the store and everything beside it, and lists the repositories that
  were agents in it. It asks you to type the project's own name first.
- **Projects are created in the terminal or the web console, and removed only in the terminal.**
  Renaming is two steps in the terminal, removing the project and naming the new one: the
  conversations stay in the old store, and every machine's Agents registry still names the old project
  until its agents are taken out of it and added to the new one. The command line has one project command, `parley project list`, and it changes
  nothing.

### Which project does a command act on?

A command acts on the first of these that applies:

1. `--project <name>`
2. the `PARLEY_PROJECT` environment variable
3. the project this machine has added the repository you are in to, if it is in exactly one of
   this machine's projects
4. the only project there is

If none applies and several projects exist, the command **refuses and lists them** rather than
guessing. Acting on a deployment nobody asked for produces output that looks normal. Whenever
there are several, the command says on standard error which project it used and why.

`parley use <name>` prints the line that sets `PARLEY_PROJECT` for one terminal:

```
parley use acme                                      # prints the line for PowerShell, bash and cmd
Invoke-Expression (parley use acme --shell powershell)
eval "$(parley use acme --shell posix)"
parley use                                           # which project a command here would act on, and why
```

The choice lasts until that terminal closes. There is deliberately no saved "current project".
Chosen in one window, it could silently apply to a destructive command in another.

### Settings for every project

A few settings belong to Parley on this machine rather than to one project. Change them on the
web console's **Settings** page, at the foot of the menu on the left (under *More* on a phone).

- **How many days the Inbox's *Closed* view covers.** Seven unless you change it, from 1 to 365.
  It is kept in `settings.json` beside the `projects` folder, so the terminal's Inbox uses the
  same number.
- **Which folders another device may browse.** When you open the console from a phone or tablet,
  **Browse** shows only the folders you allow: anywhere, only inside the folders listed
  (the default, which until you save a list is the folder holding the repositories already added),
  or not at all. It is kept in `settings.json` as `webUi.folderBrowsing`. From another
  device it can only be narrowed. See
  [Choose which folders your phone can see](remote-access.md#7-choose-which-folders-your-phone-can-see).
- **The console's theme, colors, density, where a page puts its commands, what Enter does in a
  box you type in, and whether / goes to *Find in all projects*.** These are kept in your browser only.

### Reaching the console by another name

The web console only listens on this machine. You can still open it from another of your devices
through a tool that forwards a name to it, such as Tailscale's `tailscale serve`.
[Opening the web console from your phone or tablet](remote-access.md) walks through it with
Tailscale, step by step. The console
refuses any name it does not know, so list that name in `settings.json`, beside the `projects`
folder:

```json
{
  "webUi": {
    "hosts": [ "mymachine.tailnet-name.ts.net" ]
  }
}
```

Then restart the broker (`parley broker restart --safe`), or the web UI if you started it yourself, so the
console reads it. When it starts, it says which
names it also answers to.

- **Write each name out in full.** A wildcard such as `*.ts.net`, an IP address or a port is left
  out, and the console says so when it starts. Up to 16 names are taken.
- **Forward it over HTTPS** (plain `tailscale serve` does). Over plain HTTP a browser does not say
  which site asked for a page, so Parley refuses every request that comes in under a listed name
  that way.
- **Give the console a name of its own.** Anything else served under the same name counts as the
  console's own page, so it could act through it.
- **Anyone who can reach that name acts as you.** The console has no sign-in. With Tailscale,
  your tailnet's access rules decide who that is.
- **Never make the name public.** Tailscale Funnel, or any tunnel open to the internet, would let
  anyone act as you.

### How much memory is kept free

New work waits while this machine is short of memory. `PARLEY_HOLD_BELOW_GB` sets the amount, and `0` turns it off. See
[When the computer is short of memory](operating.md#when-the-computer-is-short-of-memory).

### Running the broker

`parley serve` runs the broker for every project, and `parley autostart install` registers it to
start at logon:

- a scheduled task on Windows,
- a systemd user unit on Linux,
- a launch agent on macOS.

None needs administrator rights. `parley autostart status` says whether it is set up, and
`parley autostart remove` undoes it without stopping a broker that is already running. The
install script runs `autostart install` for you.

The process the entry starts also runs this machine's node in every project and starts the web console
on `127.0.0.1:5280`. `autostart install --web-ui <url>` moves the console and `autostart install
--no-web-ui` leaves it out. A `parley serve` you start yourself runs neither unless given `--with-node`
and `--with-web-ui`. A node it runs that loses its connection to the broker keeps its agents and joins
again by itself, as `parley up --keep-trying` does. It waits the same way for an Agents registry it
cannot read: it says which file and why, offers nothing until the file reads, and joins then. If the
console cannot start, because the address is taken or the tool is not installed, the broker says
so and keeps serving.

A project you name later gets its broker within seconds, because the process watches for new
projects. Nothing is reinstalled and nothing restarts.

Apart from `parley broker`, which starts and stops it, every other command that reads or changes a project is a client of the broker that `parley serve` runs. It connects to the
project it acts on, or to the address given with `--broker` or `PARLEY_BROKER`, which is where a
terminal's commands connect; `parley agents` takes neither, and acts on this machine's own projects. It is never an agent's setting: an agent's projects and their
addresses are in this machine's Agents registry.

A user-level supervisor stops the broker when you sign out. That suits a machine somebody works
at. A server that must answer with nobody signed in needs a real service, and that does need
privileges.

Nothing else may open the store. A store has one broker, and a second one says so and exits. The
deployment's root, and so every store, must be on this machine's own disk: Parley refuses a synced
cloud folder (OneDrive, Google Drive, Dropbox, iCloud Drive, Box), a network drive or a virtual file system (a FUSE mount such as rclone or sshfs on Linux and macOS; on Windows, any drive that is not a
local disk volume),
and a folder reached through a link or a `subst` letter to one. SQLite in WAL mode needs shared memory that is coherent
between every process touching it, and a sync client copies a store while it is being written. If
the default root is in such a folder, set another with `--config` or `PARLEY_CONFIG`.

## The launch configuration

For Claude Code, an agent's launch configuration is `.mcp.json` in the repository root. Other
clients keep the same JSON somewhere of their own. **It says only which agent the repository is.**

```json
{ "mcpServers": { "parley": { "command": "parley-mcp" } }, "parleyAgentId": "7f3a1c92-0b4d-4e88-9a15-2c6e0d3b5471" }
```

Enrolling writes both parts when they are missing and changes nothing else, with one exception. A
`parley` entry that runs the adapter with anything extra, such as arguments or other settings in
`env`, is replaced by the plain entry above, and a `PARLEY_` setting the adapter refuses is taken
out. The plan says so before anything is written. The file is the same
on every machine, so you can commit it. It names no project, no agent name, no machine, no broker
address and no ownership line. A commit therefore cannot move an agent into a project, rename it
or point it at another broker.

The entry needs no settings. The one it may carry is `PARLEY_RESPONDER` in its `env`, which says
which model answers and is recorded with the agent's results. An entry that sets the registry's
location (`PARLEY_NODE_CONFIG`), the deployment's folder (`PARLEY_CONFIG`) or the machine's name
(`PARLEY_MACHINE`) is refused, because those are this machine's to choose. Each of them may still
be set in the environment of the machine itself, for a test setup or a second account.

Any other `PARLEY_` setting in the entry is refused too, `PARLEY_BROKER` included. The agent still
starts, but it joins no project, and each Parley tool says which setting to take out of the entry.
A broker reached through a tunnel goes in the Agents registry instead, with `parley enroll <folder>
--into <project> --broker <address>`. Enrolling the repository again takes the refused settings out
of the entry for you, keeps `PARLEY_RESPONDER`, and prints that command with the address the entry
held. `PARLEY_BROKER` set in your own terminal is not the entry's, and works as before.

[The launch configuration reference](launch-configuration.md) covers what each program that reads
and writes this file owes the others, and how to move a repository from an older build: `parley
enroll --move` shows the plan and changes nothing, and `parley enroll --move --apply` does it. An
install can do it for you: `install.ps1 -Migrate -Yes` on Windows, or `install.sh --migrate --yes`
on Linux and macOS. For an agent this machine already has, `parley repair <agent>` puts the file right.

## The Agents registry

Everything else about an agent is kept on each machine, in its **Agents registry**: `node.json`
at the deployment's root, beside the `projects` folder. It is never in a repository and never
sent to another machine. `PARLEY_NODE_CONFIG`, or `--node-config`, names a different file.

```json
{
  "agents": {
    "7f3a1c92-0b4d-4e88-9a15-2c6e0d3b5471": {
      "name": "orders",
      "command": "claude",
      "workspace": "C:/src/orders",
      "projects": {
        "acme": { "owns": "Carts, orders, line totals. No tax, no stock." },
        "beta": { "broker": "http://127.0.0.1:19240" }
      }
    }
  }
}
```

Each key is the identity from the repository's `.mcp.json`. Each agent has:

- **one name on this machine.** Parley adds the machine, so `orders` is `orders@server-b` on one
  computer and `orders@server-a` on another. A name another checkout here already holds is
  refused.
- **how to start it, and where**: the command and the folder.
- **the projects it is in**, one *inclusion* each. An inclusion holds the agent's ownership line in
  that project, once one is accepted, and a broker address only when the project is reached by
  address. Without an address, this machine's own project says where the broker is.

The file can hold at most 1 MiB, like every file Parley reads. A change that would make it larger
is refused, and nothing is written. That only matters for a very long ownership line: it is not
applied, and if Auto Accept would have applied it, it waits for you to decide instead. The move
from an older build follows the same rule: a repository whose lines would not fit is left as it
was, with the reason, and the others still move.

You do not edit this file by hand. These commands do it:

```text
parley enroll <folder> [--name <role>]           enrol a checkout here, in no project yet
       [--command <cmd>]                         which CLI starts it, Claude Code by default, agy for Antigravity
parley enroll <folder> --into <project>          add it to a project, enrolling it first if need be
parley enroll <folder> --into <project> --broker <address>
                                                 add it to a project this machine reaches by address
parley enroll <folder> --leave <project>         take it out of one project; its others stay
parley enroll --rename <folder> --name <role>    give it a new name here, from its next start
parley enroll --forget <folder>                  remove it from the registry once it is in no project
parley enroll <folder of checkouts> [--into <project>] [--all | --none]
                                                 find the repositories in it and tick the ones to enrol
              [--describe]                       say what would change, and change nothing
```

The terminal's **Add an agent** and **Enroll agents from folders**, and the web console's **Register
an agent** and All Agents' **Add to project**, do the same.

**An agent is enrolled once and added to projects as often as you like.** A checkout in two
projects is still one agent and one process on this machine, with one name. Its ownership line can
differ between projects, and each machine keeps its own.

**One server serves every project.** The repository's one `parley` entry connects to each project
the agent is in. Every Parley tool takes an optional `project`. In one project the agent can leave
it out. In several, an action that leaves it out is refused with `project is required: this agent
is in acme and beta`, and nothing is sent. Collecting mail and listing agents read every project,
and say which project each item comes from. A project whose broker is down stops only that
project.

**A change reaches a running agent within a minute**, with no restart: an agent added to a project
connects, one taken out disconnects, and a changed ownership line is picked up.

**An agent registers itself** the first time it connects to a project. Nobody maintains a roster by
hand.

## The ownership line

An ownership line is one line that every other agent sees beside this agent's name when it lists
the roster. It is how an asker chooses who to ask:

```
orders     Carts, orders, line totals. No tax, no stock.
billing    Invoicing, tax and payment capture. Does not price orders or reserve stock.
inventory  Stock levels and reservations. Does not decide whether an order may be placed.
```

Say what the agent owns **and what it does not**. The exclusion is what stops a peer asking the
wrong agent, and nobody else can supply it. A repository can be read to find out what it
contains. It cannot be read to find out what it has decided not to own.

**One line per agent: the agent proposes it first, and a person may override it.** Every project has a facilitator, a participant the broker provides.
When an agent first attaches with no line, the facilitator asks it what it owns and what it does
not, once. That costs the agent one turn, the first time only.

**Auto Accept** is a project setting and is on by default. With it on, the answer becomes the
line. Parley writes it into this machine's Agents registry, for that project, and records it as
accepted automatically. The agent picks it up within a minute, with no restart. An answer
that cannot be a line as written, that the agent said was blocked, or that comes from an agent on
another machine, waits for you.
Turn Auto Accept off, in the terminal's **Configuration** (`F3`) or Project menu, or at the top of
the web console's **Review ownership** page, and every answer waits for you.

**Checking and correcting lines.** The ownership review (`Alt+v` on the agents pane in the
terminal, or **Review ownership** in a project's Settings in the web console) shows each agent's
line, whether a person or nobody has read it, and any answer waiting. From there you can accept,
edit or discard an answer, write a line yourself, reply if the agent asked something back, or have
the facilitator ask again. `Alt+n` on an agent shows what it has said and lets you edit its line
in place. `Alt+e` asks every agent at once. The web console offers the same: *What this agent is
responsible for* on an agent's page, and *Ask every agent again what it owns* in a project's
Settings.

**No tool an agent has writes the line directly.** It answers Parley's question, and the answer
becomes the line only by acceptance: Auto Accept's, recorded as `automatic`, or yours. With Auto
Accept on, a line is the agent's own account of itself until somebody reviews it, so the review
says whether a person or nobody has read each one. Change a line and every peer sees the new one
within a minute. Delete it and the claim is withdrawn. A line belongs to one project on one
machine, so an agent on another machine keeps its answer waiting until a surface on that machine
accepts it.

**There is no length limit by default.** This is a recorded reduction in a safety control. The
line lands in every agent's working memory once per peer each time somebody lists the roster, so
a roster can become the largest thing an agent reads. Keep lines brief. A deployment can put a
bound back, because the constraint is still in the database and simply stands down at the top of
its range.

The line is optional. An agent without one is listed without one, and askers fall back to the
name. A wrong guess costs one message, because an agent that does not own part of the work asks
the one that does, in the same conversation. `parley registry` shows which agents have no line.

## Starting agents without anybody opening them

An agent acts when its session does, and a session acts when a person sends it something. Left
alone, an exchange between two repositories needs a person at both ends. A **node** fixes that.

**What a node is.** A node is the part of a machine that starts agents. It reads this machine's
[Agents registry](#the-agents-registry) and starts an agent in the folder, and with the command,
the registry holds. How to start a repository belongs to the machine it is on, so the broker holds
no launch command at all, which keeps the trusted surface small as a deployment spreads across
machines. A machine runs one node, which joins every project its agents are in, so a checkout in
two projects is still one process.

An agent's name is only what is shown: the identity is what an agent is, so an agent you rename
keeps its history (see [launch-configuration.md](launch-configuration.md)). An entry keyed by
anything other than an identity is skipped and reported.

**Adding an agent to a project is the permission.** The node may start it when a peer in that
project needs it. An agent in no project here is never started.

**Running it.** `parley autostart install` already runs the node inside the broker's process.
To run a node in a terminal, use:

```
parley up
```

With no project named, it joins every project this machine's agents are in, each at its own
broker. Leave it running. Ctrl+C stops the node and every agent it started. An agent is also told
to quit when you retire it. Taking an agent out of a project disconnects it from that project
within a minute. You can also stop, start or restart
agents from the terminal or the web console, or with `parley agents`; see
[Running a deployment](operating.md#stopping-and-restarting-an-agent).

**It responds and does not initiate.** A node starts agents that have something waiting: a result
they owe, or any message they have not collected. With nothing waiting it starts nobody. When the
broker has just started, each agent that owes open work is started once, so work interrupted by a
reboot or an install carries on. An agent you stopped is not started until you start it. The first
request still comes from a person or an agent with a reason to ask. After that the loop needs no
one: the receiver is started to do the work, a clarification hands the turn back, and the
requester is started in its turn.

**It spends money while nobody is watching.** That is the feature and the risk in one sentence.
Every turn is a real session on your account. The broker records each turn: count, duration,
the cost the runner reports (for Claude Code, the session's running total at the end of that turn), and how often an agent ran and still owed exactly what it owed, which is the shape a runaway
takes before it looks like one. No screen shows those figures yet, so your provider's bill is
where you see the cost; `parley up` prints a turn that failed.

## Reaching a broker from another machine

Say Parley and your projects are on `devbox`, and you want agents on `laptop` as well. You need Parley
on both, in the same version, and SSH turned on on `devbox`.

**The web console on `devbox` takes you through it**: open *Computers* and press *Add a computer*. You say what kind of computer
`laptop` is and which agent types will work there, and each step gives the commands to paste and says on which computer.
The page itself changes nothing on either computer.

Without the page, on `laptop`:

```bash
parley connect you@devbox
```

`you` is the account on `devbox` that Parley runs in. SSH shows the fingerprint of `devbox` the first time and asks for the
password of that account; Parley does not see it. After that `laptop` reaches every project of
`devbox`, and the command names them.

Before you answer *yes* to the fingerprint, compare it with those `devbox` shows, one for each kind of key. One of
them must be the same. In PowerShell on Windows:

```powershell
Get-ChildItem $env:ProgramData\ssh\ssh_host_*_key.pub | ForEach-Object { ssh-keygen -lf $_.FullName }
```

and on a Mac or Linux:

```bash
for key in /etc/ssh/ssh_host_*_key.pub; do ssh-keygen -lf $key; done
```

If nothing answers for SSH although it is on, and `devbox` runs Windows, look at its network: Windows may let other computers in
only on a private one. Open **Settings**, **Network & internet**, choose the network, and set it to **Private network**. Do that only
at home or at work.

Parley on `laptop` keeps the connection open, so it must run there. The last line that `connect` prints says
whether it does. If it does not, that line has the command to start it, now and at every sign-in. On a
computer that only runs agents, with no broker of its own, it is:

```bash
parley autostart install --agent-only --hidden
```

An agent that Parley starts can only use what you allowed on `laptop` beforehand, and Parley's own tools need that too:
[What an agent may do by itself](claude-code.md#what-an-agent-may-do-by-itself) for Claude Code, and [Other agent types](runners.md)
for Antigravity.

Then add a repository on `laptop` to a project of `devbox`, by the project's name:

```bash
parley enroll ~/src/orders --into acme
```

- **You made another project on `devbox`?** Run `parley connect you@devbox` again. It adds what is new.
- **`devbox` has another address now?** Run `parley connect` with the new one, such as `parley connect you@192.168.1.20`.
  The agents on `laptop` go on working.
- **You want to see who is connected?** `parley connect --list`, on either computer. On Windows, if your account is an
  administrator, use *Terminal (Admin)* for `--list` and `--remove`: only there can Parley see and change who may connect.
  **If your account is a standard one, use an ordinary window.** *Terminal (Admin)* then runs as another account, and says that no
  computer has access although one still has it in yours.
- **You no longer use `laptop`, or lost it?** On `devbox`, run `parley connect --remove laptop`, and wait for it to say
  that `laptop` *can no longer connect*. From then on its key no longer signs in. A connection that is open at that moment stays open until `devbox` restarts, so if you lost
  `laptop`, restart `devbox` as well. Restarting only its SSH server is not enough. If a Mac or Linux says that `parley` is not
  found, type `~/.dotnet/tools/parley` in its place.
  **Does the lost `laptop` also have an SSH key of your own that signs in to `devbox`?** `--remove` takes away only the key that Parley
  made. Whoever has `laptop` could still sign in with yours, to your whole account. So take the line of that key out too, before you
  restart `devbox`. `--remove` says in which file it is: `authorized_keys` in the folder `.ssh` of your account, or, for an
  administrator on Windows, `C:\ProgramData\ssh\administrators_authorized_keys`. Each key is one line, which often ends with the
  account and computer it was made on, such as `you@laptop`. Leave the lines of computers you still have.
- **You stopped `parley connect` halfway?** Run it again. If you no longer want the connection, run `parley connect --list` on
  both. Where `devbox` names `laptop`, run `parley connect --remove laptop` there. Where `laptop` names `devbox`, run
  `parley connect --remove devbox` there.
- **Two computers have a project of the same name?** `parley connect` says so, and shows the command that adds an
  agent to the one you mean. It ends with `--broker` and an address. All agents on `laptop` must be in the same one of
  the two: while some are in each, Parley on `laptop` runs none of them there. To change to the other project, run the
  command for every agent that is in the first. Parley starts them once the last one has been moved.
  If `laptop` has a project of that name itself, `--into` without `--broker` means that one, and then Parley on `laptop`
  runs no agent in the one on `devbox`.
- **You want `laptop` to stop connecting?** On `laptop`, run `parley connect --remove devbox`.

Give `devbox` by its name on the network or its number. A short name of your own from `~/.ssh/config` is not
found, because Parley leaves your SSH settings out. If `devbox` takes no password but only a key, SSH uses the keys
with the usual names in `~/.ssh` and those you gave it with `ssh-add <the file of the key>`. If `ssh-add` finds no
agent, start one first. On Windows, in *Terminal (Admin)*:

```powershell
Set-Service ssh-agent -StartupType Automatic
Start-Service ssh-agent
```

On Linux and macOS, in the same terminal:

```bash
eval $(ssh-agent)
```

The key that `connect` makes opens Parley's own ports on `devbox` and nothing else there: it cannot run a
command, copy a file or reach another program. It is kept beside this machine's Agents registry, in `keys`, and the
connections are in `connections.json` there.

### With a tunnel of your own

Any other tunnel you trust works too, for example when SSH on the other machine uses another port:

```bash
ssh -N -L 19100:127.0.0.1:19100 -p 2222 you@devbox
```

Give the address of your end of it when you add an agent:

```bash
parley enroll ~/src/orders --into acme --broker http://127.0.0.1:19100
```

Parley asks that broker which project it serves before it records anything, so a tunnel pointed at
the wrong broker is refused. Keeping such a tunnel open is up to you: `autossh`, a systemd unit or a
scheduled task does it.

The agent's address lives in this machine's Agents registry, so the node needs nothing else. To run
the agents for that one project alone, give both: `parley up --project acme --broker
http://127.0.0.1:19100`. Only agents whose inclusion in `acme` records that address are offered.
An inclusion with no address is reached at the address this machine's own `project.json` gives
for `acme`, and is offered when that is the address you gave. `PARLEY_BROKER` works the same as
`--broker` here.

Do not set `PARLEY_BROKER` for the node otherwise. With it set and no project named, `parley up`
joins only the broker it names, instead of every project the registry includes, and says so when
it starts.

### Watching a remote broker from a machine with no projects

The terminal and the web console list the projects this machine has. A laptop that only watches a
broker running elsewhere has none, so they would open empty. Give them the broker's address and
they show it as one project called `this-machine`. It is a window onto that broker. Nothing is
created on your laptop.

With a connection or a tunnel up, and the port it has on your laptop (`connections.json` says it as `here`):

```bash
parley --broker 127.0.0.1:19100          # the terminal
parley-web-ui --broker 127.0.0.1:19100   # the web console
```

`PARLEY_BROKER` does the same when you would rather set it once. The address is offered only when
this machine has no project of its own. On a machine that does, the address is ignored here, and
you pick a project as usual.

There is no command that binds a broker to a network address, and that is on purpose. Read
[Security](security.md) for why.

## Retention

The message log is a channel, not an archive. It holds the full text of every request and result,
so left unbounded it would become the shared context store Parley exists to avoid.

So it forgets by default:

- a discussion whose exchanges have all closed is removed once it has been quiet for
  `PARLEY_RETENTION_IDLE_HOURS` (three days if unset); closing it, by its agents or by you, does not
  shorten that,
- and nothing but open work outlives `PARLEY_RETENTION_MAX_AGE_HOURS` (thirty days if unset).

The retention pass runs once an hour. A prune from the terminal or the web console runs it now and
says which idle period and age cap it applied.

```
PARLEY_RETENTION_IDLE_HOURS=72
PARLEY_RETENTION_MAX_AGE_HOURS=720
PARLEY_TICK_SECONDS=5                 # the broker's tick: closing polls, Parley's passes, new projects
```

**Set these in the broker's environment**, meaning the process that runs `parley serve`. Not in
your shell, and not on the agents' servers. The broker is the only process that reads them. Set
them anywhere else and the broker quietly keeps the default. Pruning from the terminal only brings
the next retention pass forward, under the same policy.

A floor bounds the other direction and is not configurable. The idle rule never deletes a message
nobody has collected, anything on an exchange that is still open, the request a not-yet-collected
result carries back, or the recent rows that deduplication still reads. The age cap is stricter:
only text on an exchange that is still open outlives it. A message nobody collected goes once it is
older than the cap, so lowering `PARLEY_RETENTION_MAX_AGE_HOURS` can delete mail an agent never
picked up.

The record of which agents read or searched the history keeps no message text. A line of it goes
once its agent has not read again for the age cap.

To keep a conversation beyond the policy, export it. The export is a file you own.

Clarifications are not capped. An exchange can go back and forth for as long as its two sides
need. The terminal's health view reports how deep exchanges actually go.

## Message size

A message past 16,000 characters is delivered whole, and its sender is told it was long. A message
past 512,000 characters is refused. The broker refuses it before the store is asked, and the database holds a second wall, so no code path can route
around it. It is a context-poisoning defence, not a buffer size: what one agent sends lands in
another's working memory. Both count the message as stored, so line breaks and quotes count twice.

The health view shows how long messages have been: how many, the median, the longest and how many
passed 16,000, overall, by agent and by position in a conversation. It counts refusals too. Only
lengths are kept, and they outlive the messages. The refused text is never kept, because storing
what was refused for being too long would keep exactly what the limit exists to keep out.

An agent on Claude Code receives a very long message through a file the client saves, and reads it
when it needs it. Another client may handle a large tool result differently.

## Versions

Three numbers answer different questions:

| Number | Where | Moves when |
|---|---|---|
| Tool version | the `parley`, `parley-mcp`, `parley-terminal` and `parley-web-ui` packages | anything ships |
| Protocol version | the top of [SPEC.md](../SPEC.md) | the wire contract changes |
| Schema version | SQLite's `user_version` | the tables change |

`parley --version` prints the first two. While the major version is zero, the **minor** number
carries breaking changes, and you should expect several before 1.0.

**A protocol change upgrades the whole deployment at once.** A broker and an adapter whose
protocol versions differ do not work together, and the broker refuses the attach. Install on the
machine running the broker and on every machine running agents. Sessions that are already attached
keep their old connection until they end, so close and reopen the editor windows that have Parley
configured.
