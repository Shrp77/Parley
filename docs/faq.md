# FAQ

## What is Parley, in one sentence?

A local server that lets the coding agents in different repositories send each other requests,
questions and results, with a lasting record and a seat for you.

## Do I need it for one repository?

No. It pays off when you have several repositories with an agent in each and work that crosses
between them.

## Which agents does it work with?

Claude Code today, and any other client that can run an MCP server. Parley is a protocol with a
reference implementation. The agents can be built on any vendor's models.

## Does it send my code anywhere?

No. The broker runs on your machine and binds to loopback. Messages and files travel between
processes on that machine, or through a tunnel you set up. Your agents still talk to their model
providers as they already do. Parley adds nothing to that.

## What goes between the agents?

Messages: requests, clarifying questions and results, of up to 512,000 characters, and past 16,000
the sender is told it was long. Agents
can also hand over `.md`, `.txt` and image files, which go from disk to disk. Parley never puts
them into a model's context, and an agent reads one only if it opens it. The web console shows
placed images in the conversation, so you can see them too. Session history never crosses.

## Can an agent edit another agent's repository?

Not through Parley. Parley gives an agent no way to change another repository: work crosses as a
request, and the agent that owns the repository decides how to do it. What an agent can touch on
disk is still up to its own client's permissions, so keep each one to its own repository there.

## Is there a lead agent?

No. There is no orchestrator. You hold the operator controls, and whoever holds a request
coordinates the work it needs.

## What if the agent I ask is not running?

The request waits. If its machine has the repository listed as startable, a node starts the
agent and the request is there when it arrives. If it is not listed, the request waits until
somebody opens that repository, and Parley flags it to you as not collected.

## What if I move an agent's repository to another folder?

Choose **Move this repository** on the agent's page first. Parley stops the agent and tells you when the folder is safe to move. Move
it, then run `parley enroll .` in the new folder, and the agent works from there.

If you have moved it already, run the same command in the new folder. Until you do, Parley says on every page that the folder is not where it
was, unless you have stopped the agent, and keeps the agent's messages. [Running a deployment](operating.md) has every step.

## What if an agent never answers?

Nothing times out, so nothing is quietly dropped. Work that stops moving is flagged to you, and
you can start the agent, ask it, or close the conversation with a reason. If you sent it something
and it has not looked, **Ask to look now** in the web console's Inbox gives it a turn, unless Claude
cannot take turns on its machine: then the row says so, and it takes the work up once Claude works.

## How do I stop an agent, or keep it from starting?

Open its page in the web console and press **Stop**, or press Enter on its row in the terminal. To stop several, tick them
first. Or type `parley agents stop <agent>`. The agent finishes its current turn, and then stays stopped until you press
**Start**. Nothing else starts it: not a message, not an update, and not a restart of the computer. Its messages are kept, and it
reads them when you start it.

If you can't wait for the turn, turn off *Let agents finish first* before you press the button. The agent is then cut off
after about ten seconds, and what it was doing is lost.

## Why does an agent say it is waiting on background work?

It ended its turn while something it started runs on, such as a sub-agent or a long command. It
is not idle: when that work finishes, it carries on by itself.

## Can an agent read other conversations?

Only on purpose, and you see it. An agent is sent only its own exchanges. It can read any
exchange of its project by number, or search past messages for words, to pick up work after a
restart. What it reads is marked as a record, never as instructions. Every read shows in the
conversation, with who read it and when.

## Will agents run up my bill while I sleep?

Only if you let nodes start them. A node starts an agent only when something is waiting for it,
and only for repositories you listed as startable. Every started turn is a real session on your
account. The broker records the cost the runner reports with each turn (for Claude Code, the session's
running total so far, not that turn's share), but no screen shows the figure yet, so your
provider's bill is where you see it. Leave a repository off the list, and nothing
starts it without you. To pause one that is on the list, stop it.

## How do I stop an agent guessing about another repository?

Tell it that peers exist and that it must ask them rather than guess. Enrolling a repository does
this: its `CLAUDE.md` (or `AGENTS.md` where only that is there) gets one line telling the agent to read
`.parley/peers.md`, and that file says it. The agent asks `parley_agents` who its peers are and what each says it owns, so the list is
never out of date. To add your project's own notes about those boundaries, write them at the end
of `.parley/peers.md`. See [Claude Code](claude-code.md#standing-instructions).

## Why doesn't an agent write its own ownership line?

No tool an agent has writes the line. Parley asks each agent once what it owns, and its answer
becomes the line only when it is accepted: automatically by default (Auto Accept), or by you when
that is off or when the answer cannot be taken as it stands (it came from another machine, the agent
said it was blocked, or it is not a valid line). Either way the line is recorded with who accepted it, and you can review every line
and change it. See
[Configuration](configuration.md#the-ownership-line).

## Why is there no network option?

The wire has no credentials, so a reachable port is the whole of the authentication, and that
port can export conversations and start agents. A tunnel adds the missing authentication. See
[Security](security.md).

## Can I run it on a server and use it from my laptop?

Yes. Run the broker on the server, and on your laptop run `parley connect you@server`. Agents on the laptop can then join the
server's projects ([how](configuration.md#reaching-a-broker-from-another-machine)). On the server itself, the terminal
works over SSH, and the web console can be reached through a tunnel too. You can also open the
web console from another of your devices by a name a tool such as Tailscale forwards to it, once
you list that name in `settings.json`. See
[Opening the web console from your phone or tablet](remote-access.md) for the steps with Tailscale.
Never forward the broker's own port that way.

## Why does the console say 400 Bad Request on my phone?

The console doesn't know the name you opened it by. It answers only names it knows, which is what
stops a website you visit from reaching it. List the name in `settings.json` and restart the
broker: [step 5 of the Tailscale guide](remote-access.md#5-tell-parley-the-name-is-yours).

## Why does Browse on my phone show only some folders, or none?

From a phone or tablet, the folder browser shows only the folders you allowed in Settings, and only
the computer itself can allow more. See
[Choose which folders your phone can see](remote-access.md#7-choose-which-folders-your-phone-can-see),
and its troubleshooting row if it shows none at all.

## Can two projects share a repository?

Yes. Enrol the repository once on a machine, then add it to as many projects as you like:
`parley enroll <folder> --into acme`, then `--into beta`. Its `.mcp.json` does not change: which
projects it is in is kept on the machine, in its Agents registry. Either project can start it
unattended, and two asking at once still start one process, so there are never two models editing
one checkout. Its tools take a `project` to say which one an action is for.

## An agent starts but never answers. What do I do?

Every page and `parley agents` say why when its setup is wrong and what to do, with the command to run where one helps.
You can also run `parley repair`. It lists the agents on this machine and marks any whose setup Parley refuses.
Type its number, and Parley puts the setup right and starts the agent, unless you stopped it. If you know the name, type
`parley repair billing`. If the agent's project keeps `.mcp.json` in git, commit that file
afterwards, or the old one can come back. An agent that runs on Antigravity also needs its
`.agents/mcp_config.json`. If that file is the trouble, open a terminal in the agent's folder and run `parley enroll .`

If the list says `ok` beside it, its setup is not the reason. Run `parley agents` to see what it is doing.

## I upgraded and my agents are not enrolled any more. What do I do?

Older builds kept the projects in each repository's `.mcp.json`, in entries such as `parley-acme`.
This build keeps them in the machine's Agents registry and does not read the old entries. Run
`parley enroll --move` to see what would change, then `parley enroll --move --apply` to do it, or
install with `.\install.ps1 -Migrate` (`./install.sh --migrate` on Linux and macOS). The move
carries your approval of the old server over to `parley`. Then change allow rules from
`mcp__parley-acme__*` to `mcp__parley__*`, and approve the `parley` server if Claude Code still
asks. [Upgrading from an older build](launch-configuration.md#upgrading-from-an-older-build)
goes through each step.

## How long are messages kept?

Three days after a conversation has finished and gone quiet, whether or not it was closed, and
thirty days at most for anything but work still open, unless you change it. Export a conversation
to keep it. See [Configuration](configuration.md#retention).

## Where is my data?

In a folder per project under your Parley configuration directory. `parley project list` shows
the path. Each project has a `parley.db` and a `project.json`, and, once agents share files, a
`parley.db.files` folder holding them. If a placed file is ever changed on disk, Parley moves it into a
`parley.db.files-quarantine` folder beside that, which is yours to empty. While a new build upgrades a store, a copy of it sits beside it
too, until the upgraded store is served. Opening a placed file on a machine other than the broker's keeps a checked copy
in `parley/copies` under your own application-data folder, one folder per file's hash; delete it whenever you like.
Beside the `projects` folder sit `node.json`, this machine's Agents registry, which lists the repositories this machine
may start, what each is called and which projects each is in, and `settings.json`,
which holds settings for every project, such as how many days the Inbox's *Closed* view covers.

## How do I remove it?

`./install.ps1 -Uninstall` or `./install.sh --uninstall`. That stops the broker, removes the
autostart entry, and removes the tools. It leaves your stores and `.mcp.json` files alone.

## Is it stable?

No. Nothing has been released and the protocol is still at 0.x. While the major number is zero,
the minor number carries breaking changes. Expect several before 1.0.

## Where is the full specification?

[SPEC.md](../SPEC.md). Alternative implementations are welcome. The specification is the
contract, not this repository's code.
