# Implementation Plan: Project membership leaves the launch configuration

**Branch**: `034-membership-out-of-launch-config` | **Date**: 2026-11-04 | **Spec**: [spec.md](spec.md)
**Input**: Feature specification from `specs/034-membership-out-of-launch-config/spec.md`

## Summary

A repository's `.mcp.json` shrinks to an identity and one `parley` entry. Each machine's `node.json` becomes its Agents registry: one name per agent, how to start it, and which projects it is in, with an ownership line per project and an address where one is needed. One adapter holds a connection per project. One node per machine serves them all. The wire gains nothing for this, and no store schema changes. Existing repositories change through one command that shows its plan.

## Approved by the owner, 2026-11-04

1. **Retire, reinstate and purge stay per project.** Removing from the registry is separate, and refused while still included.
2. **Enrolling needs no project.** `--into` does both in one line, so the one-project case stays one command.
3. **Store rows do not get shorter (corrects what I said when you chose where the registry lives).** Nothing is enrolled through them any more, but each column is still used. Dropping any is a table rebuild on live stores, for little. See `research.md` R3.
4. **One node per machine,** in place of #103's `parley-node-<project>`, because a checkout in two projects must be one process. See R4.
5. **The move reports old permission rules and does not edit them.** After it, `mcp__parley-acme__*` stops matching and a person re-allows `mcp__parley__*`. Rules cannot be written to match both. **Server approvals are the exception (the owner, 2026-12-01: "yes"):** the move renames an approved or turned-down `parley-<project>` to `parley` in `enabledMcpjsonServers` and `disabledMcpjsonServers`, in the repository's `.claude/settings.local.json` and that folder's entry in `~/.claude.json`, so the person is not asked again. It never adds an approval the person did not have, keeps `parley` turned down where an old name was, says each change in the plan first, and leaves a file it cannot read cleanly untouched and says so. See research R10.
6. **Until the move runs on a machine, its agents are told they are not enrolled.** Approved, and the owner added an install option that does the move in place: `install.ps1 -Migrate`, `install.sh --migrate`. It runs before the broker and node restart, so using it leaves no gap (FR-022a).
7. **A line for an agent on another machine stays pending until accepted on that machine.** Auto Accept on the broker's machine cannot apply it. True on `main` today, but it is the main path of your example. See R8.
8. **The smoke run goes first, as its own PR.** You chose to keep it in #103 before #103 paused.

## Since the plan was written (refreshed 2026-11-30, rebased on `main` at 0.65.13)

Phases 1 and 2 merged as #104 and #105. Features 035 to 043 merged after the plan was written, and each adds work here:

| Merged | What it adds to this feature |
|---|---|
| 038 stop, restart, kill | `restart` reads the agent's launch afresh: from the registry entry now. One process serves every project the agent is in, so a stop or restart asked in one project ends it for all of them (open question Q1) |
| 041 freeze | A freeze is kept per agent per project, but stops the one process. Whether another project may start it again is open question Q1 |
| 039, 043 background work and names | The node reports background work per process; with one process in several projects it reports to each project's broker. `parley_describe_background` takes `project` like every tool |
| 040 history reads | `parley_read_exchange` and `parley_search_history` take `project` |
| 037 images, 036 Inbox | No change beyond `project` on the file tools |
| 042 console layout | The web console enrols and withdraws (`Projects/Enrol`, `AgentWithdrawal`), and its *All Agents* page already lists every agent across projects. That page is where a person picks an agent from the registry to include in a project (T035a) |
| 038 refresh rule | SPEC §11.1 now lists three endings and `kill`, with the refresh gone (T028a) |

The SPEC.md and CLAUDE.md conflicts from the rebase were resolved toward `main`'s text, with 034's registry wording applied over it.

**Merged with `main` at 0.66.0 (2026-12-01, #118 and #119).** Git merged every file without a conflict. Three things were
decided by hand:

- **Protocol 0.23, then 0.24.** `main` took 0.22 for `exchanges_owed` on the waiting answer (#119), and this branch had taken 0.22 for
  removing the refresh (T028a). Two different wires cannot share one number, so the merge moves to 0.23 in
  `ProtocolVersion.cs`, SPEC's header and §18, and CLAUDE.md's State line. `VersionPrefix` stays at `main`'s 0.66.0 until T064. The later merge of `main` (#121's `todos`, 0.23 there) moved it to 0.24.
- **Both wire changes are kept.** `proto/parley.proto` has `main`'s `exchanges_owed = 5` and no `RefreshAgent`.
  `CountWorkToCarryOnAsync` and `BrokerRuntime.FrozenNames` come from `main`; this branch's removal of `CountOwedByAsync` stands.
- **The plugin's hook did not find the agent in a new `.mcp.json`** (fixed by T058: the hook now reads `parleyAgentId` and asks `parley waiting` by identity). `parley_waiting.py` reads `PARLEY_AGENT` from each
  `parley` or `parley-<project>` entry. A moved file has a plain `parley` entry and `parleyAgentId`, so the hook finds no
  agent and says nothing: no mail notice and no work-owed notice at `Stop`. `parley waiting --with-owed` itself works. This is
  T058's to fix, by asking `parley waiting` by identity.

**Phase 8 as built (2026-12-01).** Decided by hand, for the owner to confirm:

- **`parley up` with no project named joins every project in the registry** (`MachineNode`), and `--project` or an address
  still runs the one loop it names. `PARLEY_PROJECT` narrows it too, as it narrows every command; a repository the command
  runs in, or the only project on the machine, does not. `up --broker <address>` with no project keeps today's loop that
  announces every agent in any project; it is not yet asked which project the broker serves. **The owner, 2026-12-01:
  "don't care, no-one is using this feature yet".** So the node does not confirm a broker address at first join, and
  nothing is built for it.
- **Two addresses for one project, or an address beside an inclusion this machine's own project answers, join neither.**
  The node says so once and joins the rest. Nothing in SPEC settles which address would be right.
  (Changed by 082: beside this machine's own project, the node joins the own one. SPEC.md §4.1.3.)
- **`serve --with-node` joins only the projects it does not serve itself**, by name. A project this machine describes and
  some agent also reaches by address is the case above.
- **One `parley-node` entry**, installed by `parley autostart install --agent-only`, removed by `autostart remove
  --agent-only` or `--all`. The install scripts register none themselves: they say what to run, as #103's did.
- **A freeze stays in every including store** (research R9).

### Open questions for the owner

- **Q1. One process, several projects, one freeze.** A person stops, restarts or freezes an agent in one project. The agent's one process serves every project it is in. Does the act end it everywhere, and may another project's work start it again while it is frozen in this one?

  **Answered by the owner, 2026-11-30 (exchange #68):** "The freeze / unfreeze was always intended to be agent-centric. The purpose was to halt ALL agent operations so it could be updated, then resumed afterwards." So a freeze belongs to the agent, not to a project. One freeze halts it in every project it is in, and nothing from any project starts it or gives it a turn until the one unfreeze. Stop and restart act on the one process, so they also reach every project, and the surface says so before the person confirms. Today's per-project `frozen_utc` (migration 011) must become one freeze per agent. Whether that is the registry entry, which the node honours, or a freeze written to every including project's store together, is decided at T047a and recorded in `research.md`. SPEC §14 and §10.2 `freeze` are reworded with it.

- **Q2. What an adapter does with a bad setup, and with a name that arrives late.**

  **Decided by the owner, 2026-12-01 (exchange #68), and built:**
  1. **A bad setup starts anyway, and every Parley tool answers with what is wrong and what to run.** A bad setup is an old-format `.mcp.json`, a registry entry enrolled from another folder, a `.mcp.json` that cannot be read, or a registry that cannot be read. Before, `ServerOptions` refused the start ("Parley cannot start"), so the agent had no tools and could not say why. Now the adapter starts with no name and no links, and each tool refuses with one sentence, for example "This repository's .mcp.json is from before the Agents registry ... Run 'parley enroll --move'." The node still stops on an unreadable registry.
  2. **A `parley` entry that sets a `PARLEY_` setting that is the machine's to choose (`PARLEY_NODE_CONFIG`, `PARLEY_CONFIG`, `PARLEY_MACHINE`) is still refused at the start.** No change; `OneAdapterTests.An_entry_that_chooses_the_registry_or_the_machine_is_refused` holds it. Every other `PARLEY_` setting the entry makes, `PARLEY_BROKER` included, is refused as a bad setup under decision 1: the adapter starts with no name and each tool names the variable (`LaunchConfiguration.Refused`, held by `OneAdapterTests.An_entry_that_sets_any_other_parley_setting_starts_with_no_name_and_every_tool_says_which`). Before, it was silently ignored. `parley waiting` refuses by the same rule (`RepositoryAgentTests`). `PARLEY_RESPONDER` is the one setting an entry may make, and a variable in the machine's own environment, as for a tunnel, is not the entry's. Enrolling agrees with the adapter: an entry that makes any refused `PARLEY_` setting is not "already correct". Enrolling takes each refused setting out of the entry, keeps `PARLEY_RESPONDER`, and says so, naming `parley enroll <folder> --into <project> --broker <address>` with the address a `PARLEY_BROKER` held, because a plain entry names no project to carry it into (`EnrollmentPlanTests`). In a file from before the registry each entry names its project, and the move carries its `PARLEY_BROKER` into that inclusion's `broker` and takes it out of the entry (research R10, `TheMoveTests`).
  3. **A session started before its repository was enrolled picks up its name the first time the registry gives it one, and keeps it for the session.** Before, the name was read once at the start. Now `AdapterLinks` asks again at each look while it has no name (`ServerOptions.Again`), and the first name is kept; a rename after that still takes effect at the next start. The same holds for a bad setup a person puts right while the session runs. SPEC §4.1.2 and Principle III are reworded with it.

## Technical Context

**Language/Version**: C# on .NET 10, plus Python for the plugin's hook and shell and PowerShell for install
**Primary Dependencies**: Existing only: gRPC, the MCP server package, Terminal.Gui v2, Razor Pages. No new package
**Storage**: Project stores unchanged at schema 11. `node.json` changes shape. No migration
**Testing**: xUnit v3 on Microsoft.Testing.Platform; `[Unit]`, `[Integration]`, `[Slow]`
**Target Platform**: Windows, Linux, macOS
**Project Type**: Protocol, broker and tools
**Performance Goals**: A record change reaches a running adapter within one minute (FR-012)
**Constraints**: No route to SQLite from `Parley.Mcp`, `Setup`, `Client`, `Web`, `Terminal`. `Parley.Mcp` references neither `Broker` nor `Setup`. Live stores are kept. Loopback bind only
**Scale/Scope**: Measured here: 24 checkouts, 5 in several projects. Large change: adapter, node, enrolment, three surfaces, plugin, docs, SPEC

## Constitution Check

| Principle or boundary | Result |
|---|---|
| I. Specification is the product | Pass. SPEC changes first (FR-024) |
| II. No authority between agents | Pass. Unaffected |
| **III. Identity fixed by the launch** | **Amendment needed.** Text says the name comes "from the environment its server was started with". It will come from this machine's registry, found by the checkout's identity, read once before the first turn. The guarantee stands: no operation takes a sender, and `project` selects a connection. It is stronger in one way: a commit can no longer choose a name (R6) |
| IV. Terseness | Pass. Limits unchanged. A collection's limit applies across projects |
| V. Invariants in storage | Pass. Schema unchanged. Note that uniqueness of names on a machine is file-level, held under the catalogue's exclusive hold, and the store's own checks stand |
| Messages and files only cross | Pass. Each broker sees only its own. An agent's context already spans its projects |
| Agent and operator surfaces apart | Pass. `project` is added to agent tools only. No operator operation moves |
| No network bind | Pass. An address must be loopback unless hand-edited with today's warning |
| A store has one broker | Pass |
| Plugin ships no server config | **Reword.** It still ships none, but the rationale (a shared entry would give every repository one name) changes: the name now comes from the registry |
| `CLAUDE.md` rule: accepting a line writes `.mcp.json` first | **Changes**: writes this machine's registry first |
| `CLAUDE.md` rule: one launch key per project | **Goes**, along with `LaunchKey` |
| SPEC §4.1 argument against a shared registry | **Changes** to: a name is unique per machine, and different machines' agents are told apart by `@machine`. Stores stay per project, so its isolation argument still holds |

The amendments are owner-directed (2026-11-04). Re-check after design: no further violation.

## Project Structure

### Documentation

```text
specs/034-membership-out-of-launch-config/
├── spec.md  plan.md  research.md  data-model.md  quickstart.md
├── contracts/agent-tools-and-commands.md
├── checklists/requirements.md
└── tasks.md       (next: /speckit-tasks)
```

### Source Code

```text
src/Parley.Configuration/  NodeCatalogue.cs     registry: read, name, inclusions
                           LaunchConfiguration.cs  identity and old-file detection only
                           LaunchKey.cs         removed, and every use of it
src/Parley.Mcp/            ServerOptions.cs     registry lookup replaces environment
                           BrokerLink.cs        one per inclusion; retired stops one link
                           AdapterLinks.cs      new: the links, watching the record
                           ParleyTools.cs       `project`, and project on every result
                           ChannelNudges.cs     counts per project
                           ParleyInstructions.cs
                           Program.cs           retired no longer ends the process
src/Parley.Setup/          EnrollCommand, EnrollmentPlan, Enrolment, OwnershipLine,
                           LaunchEntries, Registering, RepositoryProjects
                           Move.cs              new: plan and apply
src/Parley.Cli/            Program.cs, NodeCommand.cs   one node, a loop per project
src/Parley.Headless/       unchanged in shape
src/Parley.Terminal/, src/Parley.Web/   add, withdraw, accept use the registry
plugins/parley/            hook reads through `parley waiting`; commands; skill
install.ps1, install.sh    --agent-only; tell the person to run the move
SPEC.md, CLAUDE.md, .specify/memory/constitution.md, docs/, README.md
```

## Order of work

Each is a separately reviewable step. 0 and 1 are separate PRs; the rest land together, because no working state exists halfway.

0. **Smoke run**, own PR off `main`, from #103's test and CI changes (R7).
1. **Small carried pieces**, own PR if clean: `--keep-trying`, pings, `BrokerEndpoint.Read`, `JoinRequest.protocol_version`. They fix real things today.
2. **SPEC and constitution**, for the owner to read, before code.
3. **Registry**: shape, reading, writing in place. Tests from `data-model.md`.
4. **Adapter**: links, `project`, failure per project. The real-client step of `quickstart.md` §2 runs **here**, early, because it can stop the design.
5. **Node**: a loop per project, one table.
6. **Enrolment and surfaces**, then `LaunchKey` removed.
7. **The move**, and a dry run on a copy of real data.
8. **Install migrate option, plugin, docs including the upgrade guide, install scripts, agent-only**.
9. **Review gate.** The owner decides how far it goes. **Decided, 2026-12-01: the gate covers all of 034's changes**, every commit on this branch, not only what changed since the last review.

## Risks

- **A resident agent without tools fails silently** if `parley` is not loaded in a non-interactive session. Docs say it loads, and stream-json is inferred. Step 4 proves it.
- **The adapter's two jobs mix**: 2,139 lines of `ParleyTools` get a new argument on each tool. A wrong link choice sends to the wrong project, so one function picks the link and a source scan holds that every tool goes through it.
- **A fleet stops at install** when installed without the migrate option, until the move runs (item 6 above). The install message must be loud. `-Force -Hidden` runs with nobody watching, so it cannot prompt: without a yes given in advance, the migrate option there shows the plan and changes nothing.
- **Size.** This is larger than #103. The review rounds have been expensive at #103's size, which is the reason for the two early PRs.

## Version

Protocol 0.24 since the second merge with `main` (0.23 after the first, when `main` had 0.22 for `exchanges_owed` and this branch 0.22 for the refresh leaving the wire, T028a); schema 11, unchanged; and a minor version bump because it breaks how repositories are configured. Bumped in the commit that changes shipped behaviour.

## Complexity Tracking

| Violation | Why needed | Simpler alternative rejected because |
|---|---|---|
| Principle III's wording amended | The owner's decision removes the name from the launch environment | Keeping `PARLEY_AGENT` in the entry leaves a role in a checked-in file, which FR-001 forbids |
