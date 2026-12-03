# Contract: what agents and people see

No wire message names a project (FR-007). The wire changes twice here (FR-012a): `RefreshAgent` is removed, and the waiting answer's `Notice` gains `move_notices_waiting`. The protocol is 0.24.

## Agent tools

Every tool below gains an optional `project`.

| Tool | With `project` left out, in one project | With `project` left out, in several |
|---|---|---|
| `parley_inbox` | That project | Collects from each, up to one collection's limit in all. What did not fit stays waiting and is counted |
| `parley_agents` | That project | Lists each, labelled |
| `parley_request`, `parley_clarify`, `parley_result`, `parley_conclude`, `parley_propose_roadmap`, `parley_describe_background` | That project | Refused |
| `parley_read_exchange`, `parley_search_history` | That project | Refused |
| `parley_file_place`, `_fetch`, `_list`, `_remove` | That project | Refused |

Rules:
- **Every result and every collected item carries `project`.** A reply repeats it.
- **In no project:** every tool answers in words that this checkout is enrolled in nothing here, or is not enrolled, and what a person runs. Nothing throws.
- **Not one of this agent's projects:** refused, listing its projects. Those names were already shown to this agent.
- **Refused for ambiguity:** `project is required: this agent is in acme and beta`. Nothing is sent.
- **Stopped link:** the act is refused with the reason (`broker cannot be reached`, `this agent is retired in acme`, `this machine left acme`). Other projects are unaffected.
- **A wake-up notice** carries counts per project and no words: `acme: 2, beta: 1`.
- `project` selects a connection and never who the caller is (Principle III).

The Server's instructions describe one adapter and several projects, and do not name any one of them.

## Commands

The surfaces rule stands: the terminal holds everything a person does, and the command line keeps `enroll` for bootstrapping and agent-only machines.

```text
parley enroll <folder> [--name <role>]              Enrol a checkout. No project needed.
parley enroll <folder> --into <project>             Add to a project. Enrols first if not enrolled.
           [--broker <address>]                     Reached by address; its registry must agree.
parley enroll <folder> --leave <project>            Withdraw this machine from one project.
parley enroll --rename <folder> --name <role>       Rename in the registry. Effective at next start.
parley enroll --forget <folder>                     Remove from the registry; refused while included.
parley enroll --move                                Show the plan for this machine. Changes nothing.
parley enroll --move --apply                        Do it.
parley enroll <folder> --move [--name <role>]       The same for one checkout, listed here or not;
           [--apply]                                --name keeps that name when its entries differ.
parley up [--keep-trying]                           Run this machine's one node with no broker.
```

```text
install.ps1 -Migrate [-Yes]          Install, then the move in place, then restart.
install.sh --migrate [--yes]         The same. Without yes, shows the plan and asks.
```

Both run `parley enroll --move` from the build just installed, so there is one implementation. The plan exits 3 when something needs moving and 0 when nothing does, which is how a plain install knows to say what to run; an apply that left a repository as it was exits 78. With nobody to ask (`-Hidden`, or no terminal) and no yes, the plan is shown and nothing changes. All of the above are documented in each command's help, `README.md`, `docs/configuration.md`, `docs/operating.md`, `docs/launch-configuration.md` and the plugin's setup commands.

Retire, reinstate and purge stay on the terminal, behind typed names, as `SurfaceTests` holds. They act on one project.

**Terminal and web**: Add to project picks from this machine's registry and asks for nothing it holds. Withdraw is per project. Only this machine's agents are offered, and a surface never writes for another machine.

## The plan `--move` shows

```text
C:/src/infra   parley-acme, parley-beta -> one entry
    records: infra, in acme and beta, with their lines
    will edit: .mcp.json (uncommitted until you commit it)
    you must: re-allow mcp__parley-acme__* in .claude/settings.json as mcp__parley__*
C:/src/orders  has different names in acme and beta: stopped, choose one with --name
C:/src/docs    could not read .mcp.json: left as it is

2 of 3 can move. Agents here stay unenrolled until they do.
```

Order for one repository: the registry is written first, then the file. If the second fails, a rerun finishes it, since the rerun reads a file still holding entries and a record already holding them, and they agree.

## Refusals

| Case | Says |
|---|---|
| Old entries in the file | This file names projects, run `parley enroll --move` |
| Registry unreadable | Which file, and why. No fallback |
| Workspace in the registry differs from this folder | This agent is enrolled from another folder; enrol this one to repoint it |
| Name held by another checkout here | Names the holder |
| By address, and the broker's registry disagrees | Names what it found. Nothing recorded |
| Forget while still included | Lists the projects |
| Accept a line with no inclusion | Not applied here, and why |
