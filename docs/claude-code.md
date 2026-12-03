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
| `/parley:write-peers` | Writes or refreshes the Peers section in the repository's standing instructions, from the live list of agents |
| `/parley:status` | Reports whether Parley is working here: tools bound, agent registered, and the Peers section matching the live list |
| `/parley:files-place`, `-list`, `-remove`, `-prune`, `-open`, `-folder`, `-problems` | Place your own files, manage the files agents have placed, and see what Parley found changed in the file location. A person has to type these; a model cannot run them |
| `parley-operator` skill | Lets you ask for a roster, what was said, or what is waiting in words instead of remembering command flags, and points you to the terminal for the rest |
| A hook | Tells an open session when mail is waiting, keeps it from going idle with mail uncollected, and asks it once to carry on when it is about to finish with work still waiting on it |

## Setting up one repository

`/parley:setup` enrols the repository on this machine and adds it to a project, then asks you to
restart the session, because that is when the Parley tools appear. The agent's name is the name
this machine already gives it or, failing that, its folder's name; give another with
`parley enroll <folder> --name <role>`, or rename it later with
`parley enroll --rename <folder> --name <role>`. Nobody writes what the agent owns: once it
attaches, Parley asks the agent, and its answer becomes its ownership line (automatically, unless
you turned Auto Accept off, in which case you accept it).

In the session that comes back, run `/parley:write-peers`. It reads the live list of agents
through the Parley tools and writes the Peers section. The order matters. The command reads the
list through the tools the restart adds, so there is nothing for it to read before then.

## Setting up many repositories

For more than three or four repositories, use `/parley:setup-many`. It finds the repositories
under a folder, lets you tick the ones to include, and does the file writes for all of them. It
never writes an ownership line, never replaces a Peers section, and never replaces an existing
`.mcp.json`. Then you read the list of agents once, at the end, so each Peers section is written
once and is correct.

Doing them one at a time is slower for a real reason. `/parley:write-peers` builds its section
from the live list of agents, and every new agent makes the sections already written out of
date.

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

## Standing instructions

The server tells every client that connects what Parley is for: peers exist in other
repositories, guessing at their code is the mistake to avoid, the inbox is pull, and a request
has to say what it wants. Each tool also describes itself.

What the server cannot know is **which** peers this repository has and **which** boundaries it
does not own. Only you can say that, and it goes in the file your client reads as standing
instructions: `CLAUDE.md` for Claude Code, `AGENTS.md` for several other tools, or a system prompt
or project rules file:

```markdown
## Peers

`billing` owns invoicing and tax. This repository computes a net order total and does not
apply VAT.

**Do not guess at billing's behaviour and do not edit its repository.** Ask it, with
`parley_request`.
```

Naming the peer and the boundary is most of the value. Without it an agent confidently invents
the other side's behaviour, which is the failure Parley exists to prevent. Having the tools
bound is not enough on its own. `/parley:write-peers` writes this section for you.

## Mail that arrives while a session is open

The inbox is pull. An agent collects its mail when it calls `parley_inbox`, and it can only do
that when its session takes a turn.

**The hook.** The plugin runs a small hook when you interact with a repository: on session start,
on each prompt, after batches of tool calls, and when the agent is about to finish its turn. If
mail is waiting, it says so in one line. When the agent is about to finish with mail uncollected,
it asks it once to call `parley_inbox` first, so the session does not go idle carrying it; that
costs one more model turn, once per turn. And when the agent is about to finish while an exchange
still waits on its next word, the hook asks it once to carry on: answer, say it is blocked, or ask
whoever can give it what it needs. An agent that is waiting on somebody else's answer says so in one
line and finishes. Work in a conversation where it is waiting on an agent you have frozen is left
out, since nothing can answer it until you unfreeze that agent. Without that, an agent could stop half way through and wait for you to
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
