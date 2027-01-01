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

Install Antigravity's CLI and sign in to it once in a terminal, so it has your credentials. Then do these steps **in this
order**. The last one starts the agent, and from then on it works on whatever it is sent, so its permissions come first.

1. [Choose what it may do without asking you](#1-choose-what-it-may-do).
2. [Put the repository's instructions where it reads them](#2-put-the-instructions-where-it-reads-them).
3. [Enrol the repository](#3-enrol-the-repository).

### 1. Choose what it may do

**First choose how Antigravity asks for permission.** If you never chose a mode, it often starts in `auto`. In
`auto` it changes files in the repository and in other repositories on the computer, reads files anywhere, makes new files in
most places, and runs commands it judges safe, all without a rule from you. The rules below are then not the limit. To make them the limit, type `/config` in `agy`
and choose *request review* for *Agent Mode* (*Default* before version 1.6.2). That saves this line in `~/.gemini/antigravity-cli/settings.json`:

```json
"agentMode": ""
```

It holds for every Antigravity session on the machine, your own too. Parley passes no mode, so an agent starts in whatever
that file says. Three things you may have set yourself still go past it: `"toolPermission": "always-proceed"` in the same file,
`--mode` or `--settings` in the agent's own command, and Antigravity's own settings for one project. The rest of this page is
about request review.

Then let Antigravity use Parley's tools. An agent often works with nobody there to approve a tool, and
Antigravity refuses a tool that needs approval and that no rule allows. You say so once on each
machine, for every agent on it. Open `~/.gemini/antigravity-cli/settings.json` (`~` is your home folder)
and add `mcp(parley/*)` to `permissions.allow`. If the file isn't there, make it with this in it:

```json
{
  "agentMode": "",
  "permissions": {
    "allow": ["mcp(parley/*)"]
  }
}
```

If the file already has rules, keep them and add this one to the list. Parley never changes this file and
never gives a session a permission itself, so the enrolment only reminds you. Without the rule the agent
starts, but its Parley tools are refused, so it can't collect its messages.

**Then allow the commands and file edits the agent's work needs.** The rule above covers Parley's own
tools and nothing else. With only that rule, an agent stops at the first command it tries, even one that
just lists a folder. Google's page says a run goes on after a refusal. In every run we made, the refusal
ended the turn, with no answer.

This example is for Windows and an agent that works in `C:\src\orders`:

```json
{
  "agentMode": "",
  "permissions": {
    "allow": [
      "mcp(parley/*)",
      "write_file(C:\\src\\orders)",
      "command(regex:(git status|Get-ChildItem)( [^;|&<>$()`\\r\\n]*)?)"
    ]
  }
}
```

- `write_file` lets the agent read and change every file in that folder, and in the folders inside it. On Windows Antigravity
  leaves out the letter of the drive, so `D:\src\orders` is open to it too, if there is one.
- The `command` rule allows the two commands it names, with ordinary arguments. It allows no
  `;`, `|`, `&`, `<`, `>`, `$`, parenthesis or backtick, and no second line. So another command can't be
  added behind an allowed one. Keep that part when you change the names.
- **Add the commands that build and test your repository**, each after another `|` inside the first brackets.
  Which ones depends on what it is written in:

  | It is written in | Add |
  |---|---|
  | JavaScript or TypeScript | `npm test\|npm run build` |
  | Python | `pytest\|python -m pytest` |
  | Go | `go (build\|test)` |
  | Rust | `cargo (build\|test)` |
  | Java | `mvn test\|gradle test` |
  | .NET | `dotnet (build\|test)` |

  With Go, the line reads ``"command(regex:(git status|Get-ChildItem|go (build|test))( [^;|&<>$()`\\r\\n]*)?)"``.
- Name only commands you would let the agent run without asking you. A build or a test runs
  the code in the repository, so whoever can change that code can run a program with it. The rule
  doesn't limit the arguments either: a command it allows can be pointed at a project or a folder outside
  the repository, or on another computer, and some build tools can be told to run any program. Some
  commands that look as if they only read can write a file too, such as `git diff --output`.
- On Windows, a `command` rule without `regex:` must match the whole line. `command(git status)` allows
  `git status` and not `git status --short`. On macOS and Linux the rules match in another way:
  [Google's page](https://antigravity.google/docs/cli/permissions.md) explains it.

On macOS and Linux, the same rules could look like this. We wrote it from Google's page and **have not tried it**:

```json
{
  "agentMode": "",
  "permissions": {
    "allow": [
      "mcp(parley/*)",
      "write_file(/home/me/src/orders)",
      "command(git status)",
      "command(ls)"
    ]
  }
}
```

There a `command` rule without `regex:` matches the start of a command, word by word, so `command(git status)` also allows
`git status --short`. It also still matches when the command writes its output to a file.
Add the commands that build and test your repository as rules of their own, such as `command(npm test)`.

These rules hold for every Antigravity session on the machine, not for one agent. Don't use
`command(*)` or `--dangerously-skip-permissions`: either lets an agent run anything, with nobody there
to see it.

**Keep no passwords or keys in a repository that an agent works in.** Parley's own tools let an agent send any file of its repository to
the other agents of its project: [what they allow](claude-code.md#what-an-agent-may-do-by-itself).

**After every change to `settings.json`, check it.** One typing mistake, such as a missing comma, makes Antigravity ignore
the whole file: your rules, and the line that chooses request review. So does a comment, or a comma after the last item of a list,
or saving it as UTF-16, which `>` does in Windows PowerShell. It then goes back to its defaults, which can be `auto`, and an agent
shows no error. This was seen with `agy` 1.6.4 on Windows, run by hand and not by Parley.

- **Parley checks the file before it starts an Antigravity agent.** While the file can't be read, no such agent on that computer
  starts, and Parley says *Antigravity’s settings file can’t be used* and where to look. The same goes for a file where `permissions`,
  or a list in it, is written as one word: Antigravity then ignores all your rules, those that refuse something too. It also goes
  for rules under `Permissions` with a capital letter, which Antigravity never uses. An agent whose command has its own `--settings`
  waits too, because Parley does not know what `agy` does with a broken file then. Correct the file, and the agents
  start by themselves for whatever waits. Agents that already run go on as they are.
- **Parley can't tell whether your rules are the ones you meant.** To see them, run `agy` in a terminal. Type `/config`: *Agent
  Mode* should say *request review* (*Default* before version 1.6.2). Then type `/permissions` to see your rules. (`/permissions` is from
  Google's pages; we have not tried it.) If the file doesn't choose request review, Parley starts the
  agent all the same, because you may want `auto`, and says so in [the broker's log](operating.md#the-brokers-log).
- **If `agy` offers to overwrite `settings.json`, don't.** That is how it tells you that the file is broken, and overwriting resets
  your rules. Choose *Exit and fix manually*. (From Google's settings page; we have not tried it.)

**Write every `\` in a Windows path twice**, as in the example. With a single one, most paths break the file. Some don't, which is
harder to notice: in `C:\build`, the `\b` is read as another character, so the file loads and the rule names a folder that does not exist.

**Restart an agent that is already running after you change the file.** We have not checked whether a running `agy` reads it again.

If an agent stops on a refused permission, [the broker's log](operating.md#the-brokers-log) names the
kind that was refused, such as `command` or `mcp`. It doesn't show the command itself, because that may
hold a password.

**`auto` mode is another way, and we have not tested it.** You need fewer rules, and you leave more to Antigravity: it runs
commands in a sandbox, and outside the sandbox it runs the ones it judges safe. An agent still needs `mcp(parley/*)`. Google
turns `auto` on by itself for personal and pay-as-you-go accounts where the sandbox works: on macOS, on most Linux systems, and on Windows 11 24H2
with the August 2026 update or a later one. Elsewhere, and for company accounts, `agy` starts in request review, also if
you ask for `auto`. [Google's page](https://antigravity.google/docs/cli/modes.md) lists what each mode allows.

**If you add `--settings` to the command**, the allow list in it replaces the one in your own settings
file for that session. It does not add to it. So repeat `mcp(parley/*)` there, and every other rule the
agent needs.
Give it the path of a settings file, not the settings themselves: Parley's `--command` keeps no `\"`, so JSON typed there
arrives broken.

### 2. Put the instructions where it reads them

Antigravity reads `AGENTS.md` and `GEMINI.md`, and never `CLAUDE.md`. If the repository was used with Claude Code, its
instructions are probably in `CLAUDE.md`, and an Antigravity agent would work without them. Copy what it needs into `AGENTS.md`
at the top of the repository. Parley does not copy them for you: enrolling only adds a line about the other agents.

### 3. Enrol the repository

**Enrol only repositories whose authors you trust.** A repository can bring a server of its own in `.agents/mcp_config.json`. When
`agy` 1.6.4 was tried on Windows, it started that server in a folder that was never marked as trusted, and the server runs as you. Other
files in `.agents` may start programs too, so finding nothing in that one does not make a repository safe.

Use `--command agy`, and name the project it joins, here `acme`:

```text
parley enroll C:\src\orders --into acme --command agy
```

With a project named, Parley also starts the agent once, so that it registers and other agents can reach it.

To see what would be written first, without changing anything, add `--describe`. The registry
remembers the command, so you only give it once. Enrolling the same repository again later, with
or without `--command`, keeps `agy`.

To go back to Claude Code, enrol it again with `--command claude`. Parley leaves
`.agents/mcp_config.json` as it is; delete it yourself if you no longer want it.

An agent that is already running goes on with the runner it was started with. Restart it to change
over. If it was held up because its old runner was signed out, out of credit or at its usage limit,
the restart lets it go: that reason says nothing about the new runner.

### If Parley was already running when you installed Antigravity

Parley doesn't know the new folder yet, and the agent does not start: the log says `'agy' would not run in …`.
*Restart* on the agent's page does not help, because it is Parley itself that has the old list of folders (the `PATH`). Two steps put it right: let Parley find `agy`, then start the agent.

**1. Let Parley find `agy`.**

- **On Windows**, restart Parley from any terminal. It lets working agents finish first. You don't need to sign out.

  ```text
  parley broker restart --safe
  ```

- **On macOS and Linux**, a restart is not enough. `parley autostart install` writes the folders that its terminal knows into
  the entry that starts Parley, with `~/.local/bin`, where `agy` goes, and `~/.dotnet/tools`. An entry made by a version
  before 0.89.0 has none of them. So open a terminal in which `agy --version` works, run the `parley autostart install` command
  again as you gave it before, and restart the computer. We tried this on
  Linux with a stand-in for `agy`, and not on macOS.

**2. Start the agent.** One that has never run is not started by the restart. Run its enrolment command again, with
`--into` and the project. One that has run before, with Claude Code for example, needs only *Start* on its page.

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
its setup file is missing or can't be used, names the file, and gives the command that puts it right:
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
- Antigravity: `--input-format stream-json --output-format stream-json`. No `-p`: Antigravity's
  streaming mode reads its prompts only from standard input. No name: Antigravity has no flag that
  names a session.

The process starts in the repository's folder. Parley adds no permission to either command: you allow
the tools in the runner's own settings.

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

For either runner, the node's output names the kind of each refused call: Claude Code's `tool_name`, or the
`action` in Antigravity's list, or the step's `tool_name` when the list grew by fewer than the calls refused. It takes only a short
name of letters, digits, `_`, `-` and `.`, names each kind once and at most five, and never gives the
command or its arguments.

Some things are read only from Claude Code, because they come from its own lines: the reasons a
runner cannot take turns (signed out, out of credit, usage limit), its background tasks, and its
usage-limit reset time. An Antigravity agent shows none of these. When one of its turns fails, no screen
says so: the agent reads as idle, and only the node's output says the turn failed. The exception is a turn that a refused
permission stopped: [Health](operating.md) shows that at once, for either runner.

When either runner's process ends by itself, the node's output gives its exit code and the end of
what it wrote to standard error. [The broker's log](operating.md#the-brokers-log) says where to read
it, and what is left out of it.

A person's *kill* of a process left running ends it only if the process is named `claude` or `agy`.

## What has been checked

These were seen in a short run of `agy` 1.6.4 on Windows, signed in:

- An agent did two whole pieces of work through Parley: it answered a question about a file, and it changed a file and
  reported it done. It had rules for Parley's tools, for a few commands that read, and for writing in its repository.
- The example rules above, with `dotnet (build|test)` added and the folder changed:
  `Get-ChildItem -Name`, `git status --short` and a file edit were
  allowed, and `git status; whoami` was refused.
- A refused call ended the turn with an empty answer, in every run that had one. The other calls of the
  same step were cancelled.
- One process takes many turns, and gives one `init` line and then one `result` line for each turn.
- `num_turns`, `duration_seconds`, `usage` and `denied_actions` are totals for the session.
- `mcp(parley/*)` in `permissions.allow` allows the tools of the `parley` server. Without a rule they are
  refused.
- `--settings` replaces the allow list in your own settings file for that session. With the rule in your
  file and a `--settings` that does not have it, the tools were refused.
- `agy` starts the server from `.agents/mcp_config.json` in the folder `agy` itself was started in, and
  passes its environment on. So `parley-mcp` finds `.mcp.json`. This needs neither `--add-dir` nor a
  folder that was marked as trusted.
- The process ends by itself soon after its standard input closes.

These have not been checked:

- **macOS and Linux.**
- **Signed out, or out of quota.** What `agy` writes then is not known. Parley does not recognise either.
- **Two refusals of the same kind.** Whether `denied_actions` gets a second entry is not known. It
  matters only if the message on the refused step changes.
- **`auto` mode**, which is what `agy` starts in where the sandbox works. Every check above was made on a Windows without the
  sandbox. There, with `--mode auto`, `agy` warned, carried on in request review and refused the command.
- **Background work.** An agent may end its turn while a helper or a command it started still runs. Claude Code then gives
  it a turn when that ends. Whether `agy` does so in this kind of session is not known. If it doesn't, the
  request waits until new work arrives or you start the agent again, and Parley doesn't show that the helper is running.

Google's pages this rests on:

- [Headless mode](https://antigravity.google/docs/cli/headless.md): the stream-json flags, the
  `user` line, the `init` and `result` events and their fields.
- [CLI reference](https://antigravity.google/docs/cli/reference.md): the flags and the formats.
- [MCP](https://antigravity.google/docs/cli/mcp.md): `.agents/mcp_config.json` and its schema.
- [Permissions](https://antigravity.google/docs/cli/permissions.md): the rules, and how they match.
- [Modes](https://antigravity.google/docs/cli/modes.md): `auto` and request review (`default` on that page), and which one it starts in.
- [Rules](https://antigravity.google/docs/rules.md): `AGENTS.md`, `GEMINI.md` and `.agents/rules`.
- [Install](https://antigravity.google/docs/cli/install.md): the command is `agy`; on Windows it is
  `agy.exe`.
- The [changelog](https://github.com/google-antigravity/antigravity-cli/blob/main/CHANGELOG.md):
  `finished_reason` (1.4.11), `denied_actions` (1.1.27).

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
   `AgentRunner`, `RunnerServers.FileOf`, `EnrollmentPlan.DescribeClientMcp`, `Enrolment` and
   `SetupHolds.RunnerFile`. If the node cannot work with some arguments, `AgentRunner.CommandRefusal`
   refuses them.
5. **The other places that ask whether an agent runs on Antigravity**. Each needs an answer for the new runner:
   `Move.Repair.cs` and `RepairCommand.cs` in `src/Parley.Setup` (Claude Code's own settings hold back a repair, and say nothing about
   another runner), `src/Parley.Configuration/RunnerSettings.cs` (the check of the settings file before a start), and
   `src/Parley.Terminal/Adding.cs` (what the person is told before they confirm adding an agent). To find them all, search `src` for `IsAntigravityCommand`.
6. **Tests**: `tests/Parley.Headless.Tests/AntigravityRunnerTests.cs` and
   `tests/Parley.Cli.Tests/EnrollingAnAntigravityAgentTests.cs` show the set to copy.
7. **Words**: `SPEC.md` (where it names the runners and how a node starts one), this page, `surfaces/runners.md`, and the `--command`
   line in the help.

Anything that is a plugin for the runner itself, rather than how Parley starts it, belongs beside
`plugins/parley`, not in `src`.
