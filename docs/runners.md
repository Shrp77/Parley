# Runners: Claude Code and Antigravity

A **runner** is the program Parley starts when it runs one of your agents unattended. Parley knows
two:

- **Claude Code** (`claude`), the default.
- **Google's Antigravity CLI** (`agy`).

Most people never think about this. If you use Claude Code, you have nothing to do. This page is
for people who use Antigravity, and for developers who want to know how the two are handled or
want to add a third.

> **Antigravity support has had only a short check against the real program**, version 1.6.4 of `agy`,
> on Windows. [What has been checked](#what-has-been-checked) says what that covered and what it
> leaves open. Try it on one repository before you rely on it.

## Using Antigravity

Install Antigravity's CLI and sign in to it once in a terminal, so it has your credentials. Then
enrol the repository with `--command agy`:

```text
parley enroll C:\src\orders --command agy
```

That is all an agent needs to use Parley's tools when Parley starts it. An agent often works with
nobody there to approve a tool, and Antigravity refuses a tool that needs approval and that no rule
allows. So Parley gives each session it starts one rule, `mcp(parley/*)`, which allows Parley's own
tools and nothing else. The rule is for that session only and is saved nowhere. Allow any other
command or tool the agent needs yourself, in Antigravity's own settings.

**For sessions you start yourself**, by running `agy` in the repository, add the same rule once on
each machine. Open `~/.gemini/antigravity-cli/settings.json` (`~` is your home folder) and add
`mcp(parley/*)` to `permissions.allow`:

```json
{
  "permissions": {
    "allow": ["mcp(parley/*)"]
  }
}
```

If the file already has rules, keep them and add this one to the list. Parley never writes this file.

**If your command has its own `--settings`**, Parley leaves it alone and adds no rule. Put
`mcp(parley/*)` in `permissions.allow` of the settings you give there. The same goes for a command with
its own `--input-format`, which Parley runs exactly as you wrote it. The enrolment reminds you in both
cases. Without the rule the agent starts, but its Parley tools are refused, so it can't collect its
messages.

**`agy` must be new enough to know `--settings`.** Version 1.6.4 is. If an agent stops as soon as it
starts, look in [the broker's log](operating.md#the-brokers-log). When it says that an older version
does not know `--settings`, update Antigravity on that machine and start the agent again.

To include it in a project at the same time:

```text
parley enroll C:\src\orders --into acme --command agy
```

To see what would be written first, without changing anything, add `--describe`. The registry
remembers the command, so you only give it once. Enrolling the same repository again later, with
or without `--command`, keeps `agy`.

To go back to Claude Code, enrol it again with `--command claude`. Parley leaves
`.agents/mcp_config.json` as it is; delete it yourself if you no longer want it.

An agent that is already running goes on with the runner it was started with. Restart it to change
over. If it was held up because its old runner was signed out, out of credit or at its usage limit,
the restart lets it go: that reason says nothing about the new runner.

## How Parley picks a runner

Each agent's entry in this machine's Agents registry (`node.json`) has a `command`. It is the
command line the node runs to start that agent. Parley looks at the first word, the executable:

| The executable | The runner |
|---|---|
| `agy`, `agy.exe` or `agy.cmd`, in any case, with or without a folder in front | Antigravity |
| anything else | Claude Code |

"Anything else is Claude Code" is on purpose. Every command written before there were two runners
is Claude Code, and a full path or a wrapper around `claude` must keep working as it did.

The check is in one place, `AgentRunner` in `src/Parley.Configuration/AgentRunner.cs`. Both the
node, which starts the process, and enrolment, which writes files into the repository, ask it.

## What Parley writes for each runner

| File | Claude Code | Antigravity |
|---|---|---|
| `.mcp.json` | the `parley` entry and the repository's identifier | the same. It is still the one file that says which agent the repository is |
| `.agents/mcp_config.json` | not written | the same plain `parley` entry: `{"mcpServers": {"parley": {"command": "parley-mcp"}}}` |
| the pointer to `.parley/peers.md` | in `CLAUDE.md`, or `AGENTS.md` if only that one is there | in `AGENTS.md`, or `GEMINI.md` if only that one is there |
| `.parley/peers.md` and `.parley/files/.gitignore` | written when missing | the same |
| `node.json` (on this machine, never in the repository) | `command` is `claude` | `command` is `agy` |

Why the extra file: Antigravity reads a workspace's MCP servers from `.agents/mcp_config.json`. Its
documentation does not mention `.mcp.json`, so without this file the agent would have no Parley
tools. And it reads `AGENTS.md` and `GEMINI.md` as rules, never `CLAUDE.md`, so a pointer there would
never be read.

`.agents/mcp_config.json` follows the same rules as `.mcp.json`:

- other servers and other keys in it are kept;
- a `parley` server that Parley did not write is refused, and nothing is written;
- a `parley` entry that starts more than the plain adapter is replaced, and the plan says so;
- nothing is written when the file is already right, so enrolling again changes nothing;
- it holds no machine path, project, name or broker, so it is the same on every machine and can be
  committed;
- it is written under the registry lock, like every file enrolment writes;
- leaving a project, forgetting the agent, retiring or purging it leave it as it is, as they leave
  `.mcp.json`. `parley repair` does not write it, so a hand-edited one is put right by enrolling
  again.

**An agent whose `.agents/mcp_config.json` is missing, or has no usable `parley` server, is not
started.** It would run with no Parley tools and look like an agent with nothing to do. Parley says
its setup file is missing or can't be read, names the file, and gives the command that puts it right:
open a terminal in the agent's folder and run

```text
parley enroll .
```

You don't need `--command agy` again. Parley then starts the agent for whatever waits for it.

If `.agents` is a link, a file, or a folder on another machine, the enrolment is refused and nothing
is written through it. This is stricter than for `.parley`, where Parley skips the folder and carries
on: an agent whose runner finds no `parley` server has no tools at all, not even ones that say what
is wrong. A refusal names the file it is about, so you know which of the two to open.

An instructions file that is not saved as UTF-8 is left as it is, for either runner, and the
enrolment says so and carries on. Save it as UTF-8 and enrol again to add the pointer.

## How the node speaks to each runner

A resident agent is one process, started once and kept running. The node writes one line to its
standard input for each turn, and reads lines from its standard output until the turn's result.
Only three things differ between the runners.

**1. What is added to the command.**

- Claude Code: `-p --input-format stream-json --output-format stream-json --verbose`, and
  `-n <agent name>` so the session is listed by name.
- Antigravity: `--settings {"permissions":{"allow":["mcp(parley/*)"]}}`, unless the command has its
  own `--settings`, and `--input-format stream-json --output-format stream-json`. No `-p`:
  Antigravity's streaming mode reads its prompts only from standard input. No name: Antigravity has
  no flag that names a session.

The process starts in the repository's folder. When the command is an `agy.cmd`, the two parentheses in
the rule are written `\u0028` and `\u0029`, which mean the same in JSON. Windows runs such a file
through its command prompt, which could take a plain parenthesis as part of its own language.

Parley adds no permission to a Claude Code command. There, you allow the tools in Claude Code's
settings, as [Claude Code](claude-code.md) says. What is allowed is the same for both runners: the tools
of the `parley` server.

A command that already names `--input-format` is used exactly as written, for either runner. An
Antigravity command is refused when it has `-p`, or `--output-format` set to anything but
`stream-json`. `-p` gives one prompt where a resident session needs many, and Antigravity only
accepts stream-json input together with stream-json output. `parley enroll` refuses such a command
before it writes anything. The node refuses it too, because the registry can be edited by hand.
Both forms of a flag count: `--output-format json` and `--output-format=json`.

**2. The line that gives a turn.**

- Claude Code: `{"type":"user","message":{"role":"user","content":[{"type":"text","text":"…"}]}}`
- Antigravity: `{"event":"user","message":{"content":"…"}}`

**3. How the lines that come back are read.** Both are turned into the same internal events, so
everything after that (turn reports, timeouts, restarts) is shared.

| | Claude Code | Antigravity |
|---|---|---|
| session start | `{"type":"system","subtype":"init","session_id":…}` | `{"event":"init","conversation_id":…}` |
| turn end | `{"type":"result",…}` | `{"event":"result","result":{…}}` |
| error | `is_error: true` | any `status` but `SUCCESS`, or an `error` |
| why it stopped | `stop_reason` | `finished_reason`, else the `status` |
| cost | `total_cost_usd` | not reported, so 0 |
| model turns | `num_turns` | how much `num_turns` grew since the last turn |
| refused tool calls | `permission_denials` | the tool steps refused in the turn, or how much `denied_actions` grew if that is more |
| turns started by the runner itself | `origin` | not reported, so every turn is one the node gave |

Antigravity's `result` line gives totals for the whole session, not for the turn that ended. So Parley
takes away what it had already counted for the same process. A refused call is also a line of its own, in
the turn it belongs to: a `step_update` with state `ERROR` and a message that starts `permission check
failed for`. Parley counts those first, because each one is one refused call. The list in the `result`
is the second sign, in case the words of that message change.

Some things are read only from Claude Code, because they come from its own lines: the reasons a
runner cannot take turns (signed out, out of credit, usage limit), its background tasks, and its
usage-limit reset time. An Antigravity agent shows none of these. When one of its turns fails, no screen
says so: the agent reads as idle, and only the node's output says the turn failed.

When either runner's process ends by itself, the node's output gives its exit code and the end of
what it wrote to standard error. [The broker's log](operating.md#the-brokers-log) says where to read
it, and what is left out of it.

A person's *kill* of a process left running ends it only if the process is named `claude` or `agy`.

## What has been checked

These were seen in a short run of `agy` 1.6.4 on Windows, signed in, with a stand-in for Parley's adapter:

- One process takes many turns, and gives one `init` line and then one `result` line for each turn.
- `num_turns`, `duration_seconds`, `usage` and `denied_actions` are totals for the session.
- `mcp(parley/*)`, given with `--settings`, allows the tools of the `parley` server for that session.
  Without a rule they are refused.
- `agy` starts the server from `.agents/mcp_config.json` in the folder `agy` itself was started in, and
  passes its environment on. So `parley-mcp` finds `.mcp.json`. This needs neither `--add-dir` nor a
  folder that was marked as trusted.
- The process ends by itself soon after its standard input closes.

These have not been checked:

- **A whole piece of work through Parley** by an Antigravity agent, from the request to the result.
- **macOS and Linux.**
- **Signed out, or out of quota.** What `agy` writes then is not known. Parley does not recognise either.
- **Your own rules beside `--settings`.** Whether the rules in your `settings.json` still apply in a
  session that is given `--settings` is not known. If an agent is refused something your settings allow,
  this may be why.
- **Which version of `agy` first knew `--settings`.**
- **Two refusals of the same kind.** Whether `denied_actions` gets a second entry is not known. It
  matters only if the message on the refused step changes.

Google's pages this rests on:

- [Headless mode](https://antigravity.google/docs/cli/headless.md): the stream-json flags, the
  `user` line, the `init` and `result` events and their fields.
- [CLI reference](https://antigravity.google/docs/cli/reference.md): the flags and the formats.
- [MCP](https://antigravity.google/docs/cli/mcp.md): `.agents/mcp_config.json` and its schema.
- [Rules](https://antigravity.google/docs/rules.md): `AGENTS.md`, `GEMINI.md` and `.agents/rules`.
- [Install](https://antigravity.google/docs/cli/install.md): the command is `agy`; on Windows it is
  `agy.exe`.
- The [changelog](https://github.com/google-antigravity/antigravity-cli/blob/main/CHANGELOG.md):
  `finished_reason` (1.4.11), `denied_actions` (1.1.27).
- The help of `agy` 1.6.4: `--settings`.

## Adding a third runner

A new runner touches these places, and they change together:

1. **`RunnerKind` and `AgentRunner.DetectKind`** (`src/Parley.Configuration/AgentRunner.cs`): a new
   value, and the executable name that means it. Add the process name to `IsAgentProcessName` so a
   kill can end it.
2. **`InvocationCommand.Parse`** (`src/Parley.Headless/InvocationCommand.cs`): the arguments the node
   adds, as a list beside `ProtocolArguments` and `AntigravityProtocolArguments`.
3. **`ResidentAgent`** (`src/Parley.Headless/ResidentAgent.cs`): the turn line in `BuildTurnMessage`,
   and a reader beside `ReadClaude` and `ReadAntigravity` that maps the runner's lines onto
   `RunnerEvent`. Read only fields the runner documents.
4. **Enrolment**, if the runner does not read `.mcp.json` or `CLAUDE.md`:
   `EnrollCommand.InstructionsFile` for the instructions file, and the server file in
   `AgentRunner`, `EnrollmentPlan.DescribeClientMcp` and `Enrolment`.
5. **Tests**: `tests/Parley.Headless.Tests/AntigravityRunnerTests.cs` and
   `tests/Parley.Cli.Tests/EnrollingAnAntigravityAgentTests.cs` show the set to copy.
6. **Words**: `SPEC.md` (where it names the runners and how a node starts one), this page, `surfaces/runners.md`, and the `--command`
   line in the help.

Anything that is a plugin for the runner itself, rather than how Parley starts it, belongs beside
`plugins/parley`, not in `src`.
