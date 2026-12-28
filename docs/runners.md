# Runners: Claude Code and Antigravity

A **runner** is the program Parley starts when it runs one of your agents unattended. Parley knows
two:

- **Claude Code** (`claude`), the default.
- **Google's Antigravity CLI** (`agy`).

Most people never think about this. If you use Claude Code, you have nothing to do. This page is
for people who use Antigravity, and for developers who want to know how the two are handled or
want to add a third.

> **Antigravity support is built from Google's documentation and has not been run against `agy`
> itself.** The section [What has not been checked](#what-has-not-been-checked) lists what that
> leaves open. Try it on one repository before you rely on it.

## Using Antigravity

Install Antigravity's CLI and sign in to it once in a terminal, so it has your credentials. Then
enrol the repository with `--command agy`:

```text
parley enroll C:\src\orders --command agy
```

Then let Antigravity use Parley's tools. An agent often works with nobody there to approve a tool, and
Antigravity refuses a tool that needs approval and that no rule allows. One way that covers every agent
on the machine is Antigravity's own settings file. Open `~/.gemini/antigravity-cli/settings.json` (`~`
is your home folder) and add `mcp(parley/*)` to `permissions.allow`:

```json
{
  "permissions": {
    "allow": ["mcp(parley/*)"]
  }
}
```

If the file already has rules, keep them and add this one to the list. Parley never writes this file,
so the enrolment only reminds you. If nothing allows them, the agent starts, but its Parley tools are
refused, so it can't collect its messages.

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
- Antigravity: `--input-format stream-json --output-format stream-json`, and
  `--add-dir <the repository, as an absolute path>`. No `-p`: Antigravity's streaming mode reads
  its prompts only from standard input. No name: Antigravity has no flag that names a session.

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
| refused tool calls | `permission_denials` | the number of entries in `denied_actions` |
| turns started by the runner itself | `origin` | not reported, so every turn is one the node gave |

Some things are read only from Claude Code, because they come from its own lines: the reasons a
runner cannot take turns (signed out, out of credit, usage limit), its background tasks, and its
usage-limit reset time. An Antigravity agent shows none of these. When one of its turns fails, no screen
says so: the agent reads as idle, and only the node's output says the turn failed.

When either runner's process ends by itself, the node's output gives its exit code and the end of
what it wrote to standard error. [The broker's log](operating.md#the-brokers-log) says where to read
it, and what is left out of it.

A person's *kill* of a process left running ends it only if the process is named `claude` or `agy`.

## What has not been checked

These are the places where Parley's code assumes something Google's documentation does not say.
Each needs a real `agy` run to settle:

- **Which folder Antigravity starts `parley-mcp` in.** Parley's adapter finds its agent by reading
  `.mcp.json` in the folder it starts in. Antigravity's documentation lets a server name a `cwd`
  but does not say what happens when it names none. If Antigravity starts the adapter somewhere
  other than the repository, the agent will have Parley's tools but no name, and they will say so.
  Parley cannot write a `cwd` into the file, because that would put a machine's path into a
  committed file.
- **Whether `--add-dir` is needed.** The original change added it because a headless `agy` was seen
  to skip `.agents/` without it. Google's documentation neither says this nor contradicts it. It is
  harmless: since `agy` 1.5.32, `--add-dir` no longer replaces the working directory as the main
  workspace.
- **Workspace trust.** Google's MCP page says a repository's `mcp_config.json` is blocked in
  Restricted Mode until the workspace is trusted. It says this of the Antigravity app; whether a
  headless `agy` asks, or needs trust given in advance, is not documented.
- **The shape of `denied_actions`.** The changelog names it but not its shape. Parley counts the
  entries of an array and reads anything else as none.
- **Permissions.** Since `agy` 1.5.7, headless runs use `auto` mode when it is available, and an
  action that needs approval is refused without stopping the run. Parley adds no permission flag. The
  rule in [Using Antigravity](#using-antigravity), `mcp(parley/*)` in `permissions.allow` of
  `~/.gemini/antigravity-cli/settings.json`, has not been tried with a real `agy` run. It covers only
  Parley's tools: allow the other commands and tools the agent needs as well.
- **Settings for one session.** The help of `agy` 1.6.4 lists `--settings`, which gives settings for one
  session and saves nothing. It may be another way to allow Parley's tools. Parley does not use it, and
  it has not been tried.

Google's pages this rests on:

- [Headless mode](https://antigravity.google/docs/cli/headless.md): the stream-json flags, the
  `user` line, the `init` and `result` events and their fields.
- [CLI reference](https://antigravity.google/docs/cli/reference.md): `--add-dir`, `--conversation`,
  the formats.
- [MCP](https://antigravity.google/docs/cli/mcp.md): `.agents/mcp_config.json` and its schema.
- [Rules](https://antigravity.google/docs/rules.md): `AGENTS.md`, `GEMINI.md` and `.agents/rules`.
- [Install](https://antigravity.google/docs/cli/install.md): the command is `agy`; on Windows it is
  `agy.exe`.
- The [changelog](https://github.com/google-antigravity/antigravity-cli/blob/main/CHANGELOG.md):
  `finished_reason` (1.4.11), `denied_actions` (1.1.27), `--add-dir` fixes (1.5.32, 1.6.1).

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
