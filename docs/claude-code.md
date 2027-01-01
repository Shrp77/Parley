# Using Parley with Claude Code

Parley works with Claude Code without any plugin. You enroll repositories from the terminal, the
web console or `parley enroll`, as [Getting started](getting-started.md) describes, and the
agents in your Claude Code sessions get the Parley tools.

Parley also ships a Claude Code plugin, and this repository is its marketplace. It is optional. It
adds commands and a hook that make Claude Code nicer to use with Parley:

```
/plugin marketplace add Shrp77/Parley
/plugin install parley@parley
```

The plugin does not install the server. Until the first release you build the tools from a clone
(see [Getting started](getting-started.md)). Install them first.

## What the plugin gives you

| Part | What it is for |
|---|---|
| `/parley:setup` | Sets this repository up as a Parley agent: checks the tools, writes the launch configuration, and sends you to restart |
| `/parley:setup-many` | Does the same for several repositories at once |
| `/parley:write-peers` | Writes or refreshes `.parley/peers.md`, and moves an older Peers section out of the standing instructions into it, keeping your own lines word for word |
| `/parley:status` | Reports whether Parley is working here: tools bound, agent registered, and the pointer to `.parley/peers.md` in place |
| `/parley:files-place`, `-list`, `-remove`, `-prune`, `-open`, `-folder`, `-problems` | Place your own files, manage the files agents have placed, and see what Parley found changed in the file location. A person has to type these; a model cannot run them |
| `parley-operator` skill | Lets you ask for a roster, what was said, or what is waiting in words instead of remembering command flags, and points you to the terminal for the rest |
| A hook | Tells an open session when mail is waiting, keeps it from going idle with mail uncollected, and asks it once to carry on when it is about to finish with work still waiting on it |

## What the hook needs

The hook is a small Python script, so it needs two things on the machine. Without them Parley still works, and an agent
still collects its mail when it calls `parley_inbox`, but nothing tells an open session that mail is waiting, and heavy
commands do not wait for memory.

- **Python 3.9 or later.** With an older one the hook says nothing, and no error shows. On Windows, install it from
  [python.org](https://www.python.org/downloads/). The hook does not use the Python that the Microsoft Store puts in
  place, because each start of it can make Windows keep more memory ([more about
  that](operating.md#when-windows-loses-memory-to-appxsvc)). If that is the only one there, the agent is told as its
  session starts, so it can tell you.
- **On Windows, Git Bash,** which comes with [Git for Windows](https://git-scm.com/download/win).

## Setting up one repository

`/parley:setup` enrols the repository on this machine and adds it to a project, then asks you to
restart the session, because that is when the Parley tools appear. The agent's name is the name
this machine already gives it or, failing that, its folder's name; give another with
`parley enroll <folder> --name <role>`, or rename it later with
`parley enroll --rename <folder> --name <role>`. Nobody writes what the agent owns: once it
attaches, Parley asks the agent, and its answer becomes its ownership line (automatically, unless
you turned Auto Accept off, in which case you accept it).

Enrolling adds one line to `CLAUDE.md` (or `AGENTS.md` where only that is there) that tells the agent to
read `.parley/peers.md`, and writes that file. You only need `/parley:write-peers` if the repository
was set up before, and still has a longer Peers section in that file: enrolling says so. Run it in the session that comes back
after the restart, because it needs the Parley tools.

## Setting up many repositories

For more than three or four repositories, use `/parley:setup-many`. It finds the repositories
under a folder, lets you tick the ones to include, and does the file writes for all of them. It
never writes an ownership line, never rewrites an older Peers section, and never replaces an existing
`.mcp.json`. No list of agents is written into any repository, so adding an agent later changes
none of these files. Run `/parley:write-peers` afterwards only in the repositories it says still
have an older Peers section.

Before anything is written, it tells you how many repositories will be listed as startable. A
peer's request can start each of them while nobody is watching. `parley enroll --describe`
reports the same thing and changes nothing.

## The launch configuration

A repository's `.mcp.json` says only which agent it is, with one plain `parley` entry:

```jsonc
{
  "parleyAgentId": "7f3a1c92-…",           // the repository's identity, written once by enrolling
  "mcpServers": {
    "parley": { "command": "parley-mcp" }  // the same on every machine and in every project
  }
}
```

The agent's name, its projects and its ownership lines are kept on each machine, in its Agents
registry, never in the repository. [Configuration](configuration.md#the-agents-registry) explains
it. Because the server is always called `parley`, its tools are always `mcp__parley__…`, such as
`mcp__parley__parley_inbox`, whichever projects the agent is in. A rule that allows them is
`mcp__parley__*`.

**Upgrading from an older build?** Older builds wrote one entry per project, such as
`parley-acme`, so Claude Code knew the tools as `mcp__parley-acme__…`. The move carries your
approval of the old server over to `parley`. Change your allow rules to `mcp__parley__*`, and
approve the `parley` server if Claude Code still asks.
[Upgrading from an older build](launch-configuration.md#upgrading-from-an-older-build) goes
through it step by step.

Three things catch people out:

- **A tracked `.mcp.json` only exists on the branches that contain it,** so which branch is checked out
  decides whether the agent exists. If you add the entry on a feature branch, the agent exists
  while that branch is checked out and is absent everywhere else. Nothing reports an error. The session starts without the tools. Put the entry on the
  branch everything else is cut from.
- **A session reads the file once, when it starts.** Fixing the file, or switching branches, does
  nothing for a session that is already open. Restart it.
- **`claude mcp list` can say "connected" while a session has no Parley tools.** They are
  different processes, reading at different times.

## What an agent may do by itself

When Parley starts an agent, nobody is there to say yes. Claude Code then refuses every tool that you have not allowed,
and that includes Parley's own. The agent then reads no message and answers none, and Parley shows that it was refused something. So
allow Parley's tools **once on each computer**, before you enroll the first repository there:

1. Start `claude`. If it asks whether you trust the folder, and it is your own, choose **Yes**. Then type `/permissions` and press Enter.
2. Under **Allow**, press the down arrow once, so that **Add a new rule** is chosen, and press Enter. Type `mcp__parley__*` and press Enter.
3. Choose **User settings**, so that it holds for every repository.
4. Press **Esc** to leave the list, and type `/exit` when you are done here.

With that rule alone an agent can:

- read the files of its repository, answer requests, and send requests of its own to you and to the other agents of its project;
- read and search every conversation of its project, also those it took no part in;
- save in its repository a text file or an image that you or an agent placed in its project, also in place of one that is there;
- send any file of its repository to you and to the other agents of its project. Parley checks the name that a file is sent under, and not
  what is in it: a file of settings can go out as `settings.txt`.

So **keep no passwords or keys in a repository that an agent works in**, also not in a file that git ignores.

**Enroll only repositories whose authors you trust.** The rule above is about what the agent may do. A repository can also bring programs
of its own: hooks in its `.claude/settings.json`, and servers in its `.mcp.json`. Parley starts Claude Code with `claude -p`, and
[started that way](https://code.claude.com/docs/en/headless) Claude Code runs them without asking, also in a folder you never trusted. No
rule is needed, and they run as you. So whoever can change the repository can run a program on that computer. Those two files are not
the only places: other settings files and the repository's own skills can start programs too
([the whole list](https://code.claude.com/docs/en/permissions#what-runs-before-you-trust-a-folder)). So finding nothing in them does not
make a repository safe. If you don't trust its authors, don't enroll it.

Allow what else its work needs:

- **Changing files.** Type `/config` and press Enter, go down to **Default permission mode**, and press the arrow to the right until it says
  **Accept edits**. The agent can then change almost every file in its own repository, and none in another folder.
- **Commands.** Each needs a rule, added like the first: `Bash(npm test *)`, for example. A command you allow may be used with
  anything after it, also with a folder outside the repository, and some options run other code. And a build or a test runs code from
  the repository, so whoever can change that code can then run a program on that computer.

These settings hold for the windows you open yourself too. A window of your own starts in *Auto* mode when you have chosen nothing, but
an agent that Parley starts does not. [Claude Code's page on permissions](https://code.claude.com/docs/en/permissions)
explains the rules, and [its page on modes](https://code.claude.com/docs/en/permission-modes) what each mode lets through.

Antigravity has rules of its own: [Other agent types](runners.md).

## Standing instructions

The server tells every client that connects what Parley is for: peers exist in other
repositories, guessing at their code is the mistake to avoid, the inbox is pull, and a request
has to say what it wants. Each tool also describes itself.

Enrolling adds one short line to the repository's standing instructions, `CLAUDE.md`, or `AGENTS.md` where
only that one is there (a tool that reads only `AGENTS.md` will not see a line in `CLAUDE.md`):

```markdown
## Peers

Other repositories' agents are reachable through Parley: read `.parley/peers.md` before you send or answer a Parley request.
```

`.parley/peers.md` says how work and files cross between repositories, and that the agent must not
guess at another repository but ask it. It is the same in every repository and is meant to be
committed. It does not list the other agents: `parley_agents` does that whenever the agent asks,
with what each one says it owns. Your instructions stay small however many agents there are.

What Parley cannot know is how **your** project reads those boundaries: which document wins when a
peer's claim conflicts with it, or which boundaries are still open. Add lines like that to the end
of `.parley/peers.md`. `/parley:write-peers` keeps them, word for word, whenever it refreshes the file.

Files fetched without a destination go in `.parley/files/`, which has its own `.gitignore`, so they
never show in `git status`. Copy one where it belongs if you want to keep it.

## Mail that arrives while a session is open

The inbox is pull. An agent collects its mail when it calls `parley_inbox`, and it can only do
that when its session takes a turn.

**The hook.** The plugin runs a small hook when you interact with a repository: on session start,
on each prompt, after batches of tool calls, and when the agent is about to finish its turn. If
mail is waiting, it says so in one line. When the agent is about to finish with mail uncollected,
it asks it once to call `parley_inbox` first, so the session does not go idle carrying it; that
costs one more model turn, once per turn. And when the agent is about to finish while an exchange
still waits on its next word, the hook asks it once to carry on: answer, say it is blocked, or ask
whoever can give it what it needs. An agent that is waiting on somebody else's answer, or on a
helper or a command of its own that still runs, says so in one line and finishes. Work in a conversation where it is waiting on an agent you have stopped is left
out, since nothing can answer it until you start that agent. Without that, an agent could stop half way through and wait for you to
notice: nothing gives it another turn until something new arrives, and for a session you opened
yourself Parley cannot even see that it stopped. It
asks again at each finish for as long as that work is left, so it costs one more model turn each time. In a repository where the Parley server cannot start,
collecting never succeeds, so that extra turn comes every time until the server is fixed. It
reports counts only, never contents, so a message cannot reach the agent without the wrapping
that marks it as data. To find out, it runs `parley waiting` in the repository, which looks the
agent up in this machine's Agents registry and asks every project it is in. It is silent when
nothing is waiting, silent in repositories that are not Parley agents, and silent on any error. That also means a hook
that never ran looks the same as a hook with nothing to say. The
[plugin's own README](../plugins/parley/README.md) shows how to check it by hand.

**The channel.** `parley-mcp` is also a Claude Code
[channel](https://code.claude.com/docs/en/channels). When work arrives it pushes an event saying
how much is waiting, and the session calls `parley_inbox`, with nobody typing. Channels are in
research preview, and Parley is not on the approved list, so you opt in when you start the
session, naming the server:

```
claude --dangerously-load-development-channels server:parley
```

Claude Code shows a warning you confirm once per start. Without the flag, nothing is pushed and
the hook is all there is. The event carries counts of the waiting mail, never what anybody said; whether
work is still waiting on the agent is told only by the hook, when the agent is about to finish.

## Why the plugin ships no server configuration

A plugin can bundle an MCP server, but Claude Code keeps a plugin's configuration per user, not
per repository. A bundled server would start in every folder you open, enrolled or not. The
repository's own entry is what says Parley runs there, and its identity is what this machine's
Agents registry looks up to give the agent its name. Enrolling writes that entry for you.

## Other clients

The protocol does not care which client an agent lives in. Any MCP client can run `parley-mcp`,
and the server's own instructions reach every client that speaks MCP. The Claude Code plugin is
the only integration that ships today. An equivalent for another client belongs beside it.

## Next

- [Configuration](configuration.md)
- [Running a deployment](operating.md)
