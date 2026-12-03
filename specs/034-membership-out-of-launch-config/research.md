# Research: Project membership leaves the launch configuration

Evidence labels: **measured** was run or counted, **read** comes from this repository's code or spec, **docs** comes from the Claude Code documentation, and **to verify** has not been shown and has a step in `quickstart.md`.

## R1. A renamed server entry in the client

**Decision**: The entry is named `parley`. The move scans each repository's `.claude/settings*.json` and the person's `~/.claude/settings.json` for permission rules naming old entries, and reports them without editing them. Server approvals are different: the move renames them in the repository's `.claude/settings.local.json` and in the folder's entry in `~/.claude.json` (the owner, 2026-12-01; see R10, "Server approvals are renamed"). Approvals in any other settings file are reported, not edited. It stops a repository's move if `parley` is listed in `disabledMcpjsonServers`.

**Rationale**:
- **docs**: Permission rules match by server name (`mcp__<server>__*`), so a rule for `parley-acme` stops matching. `mcp__parley*` is not a documented allow form, so old rules cannot be written to survive.
- **docs**: Non-interactive sessions (`-p`) load project servers without asking, and a `disabledMcpjsonServers` entry blocks a server in every mode. That a stream-json session behaves like `-p` is inferred. **To verify**, because a resident agent left without tools would fail silently.
- **docs**: Interactive sessions prompt for `.mcp.json` servers. Whether a new name prompts again is not documented. **To verify**.
- **measured**: This repository's own `.claude/settings.local.json` lists `parley` and one `parley-<project>` entry in `enabledMcpjsonServers`, with `enableAllProjectMcpServers` on. `parley` in that list is already the wanted name.
- **read**: `src`, `plugins`, `docs` and the install scripts hold no `mcp__parley` permission rule of their own, so Parley ships nothing to change. Only a person's own settings can name old entries.
- Those settings files can be committed, so an old rule is another place a project name sits in a repository. Reporting it lets the person remove it. Editing a person's permission settings without being asked is not acceptable.

**Alternatives**: rewriting permission rules in the move (rejected, it changes what an agent may do); launching resident agents with `--mcp-config` to avoid approval (rejected for now: the docs do not say it skips approval, and it would be a second way to configure the adapter).

**Run by hand, 2026-12-01 (T024), with Claude Code 2.1.333.** It used a throwaway git repository outside every checkout. Its `.mcp.json` held one `parley` entry with no `env`, plus `parleyAgentId`. The registry was a temporary `node.json` naming the agent `infra` in `acme`, behind a broker address on a dead port. `PARLEY_NODE_CONFIG` and `PARLEY_CONFIG` were set in the client's environment, not the entry's, and every other `PARLEY_` variable was cleared. Nothing reached the live deployment.

- **As the node starts an agent** (`claude -p --input-format stream-json --output-format stream-json --verbose`, with the turn written about ten seconds later): the init event reported `parley` as `connected` with all 14 tools under `mcp__parley__parley_*`, and the model listed all 14.
- **A tool call** (`parley_agents`, allowed with `--allowedTools`) came back as the adapter's own sentence: `Parley cannot act in acme: acme's broker cannot be reached at http://127.0.0.1:1; Parley tries again every 10 seconds.` No approval prompt was needed for the project's server in print mode.
- **With the prompt given on the command line** (`claude -p "..."`), the init event listed the tools, but the model answered that the server was still connecting and it had no Parley tools. The first model call came before the server had connected. Today's `parley-<project>` entries have the same timing, so this is not new, but it matters if the node writes a turn the moment a process starts. Check, at T047, how soon after a launch the node writes the first turn.

The design stands: a node-started agent loads its tools from one plain entry.

## R2. How the tools name a project

**Decision**: Every tool that acts in a project takes an optional `project` argument. Every result names `project`. With one inclusion it may be left out; with several it is required, except on `parley_inbox` and `parley_agents`, which read every project when it is left out.

**Rationale**:
- **read**: Exchange ids are integers per store (`exchanges(id, ...)`), and conversation ids are unique only within a project. Both repeat across projects, so neither can pick one.
- **read**: A bare role or a whole name can exist in two projects, so a recipient cannot pick one either. FR-009 forbids inferring from them.
- A plain argument is one rule for all tools. The reply to a message simply repeats the project the message came with.
- It does not touch Principle III: `project` chooses a connection, and never who the caller is. The agent has one name in all projects, and a project it is not included in is refused.
- The list of tools never changes, so no `tools/list_changed` is needed. The server's instructions are static text about several projects. **Docs** do not say whether instructions are reread, so nothing depends on it.

**Alternatives**: qualified ids such as `acme:42` (rejected: a new id grammar parsed by the adapter, and it does not cover `to`); one tool set per project (rejected: that is what one entry removes); a "current project" set by a call (rejected: hidden state, and one wrong reply goes to the wrong project).

## R3. What a project's store row must hold

**Decision**: No schema change. The row stays as it is (schema 11 today), and nothing is enrolled through it. This is plainer than "short row", the phrase given to the owner when choosing where the registry lives, and it should be corrected with them.

**Rationale** (**read**, `001_initial.sql` and later migrations):

| Column | Why it stays |
|---|---|
| `name`, `role`, `machine` | Primary key and routing. Many tables refer to `name` (the migrations hold about 27 references to agents) |
| `identity` | How an attach under a new name renames the row (§4.1.1) |
| `owns` | Per project (FR-015a). The roster reads it, and *pending* compares it with the machine's line |
| `connected`, `changed_utc` | Presence is per broker (§4.0) |
| `status` | Retired is per project (FR-017a) |
| `adapter`, `tier` | Routing and the adapter/seat tie |
| `workspace` | Attach compares it (§4.1.1), and a person's surfaces show it |
| `session_ref`, `adapter_config` | Read by `SeatBook` and `AgentsService`, so dropping them is a separate change |

Dropping a column is a table rebuild on live stores to save a few text fields, so it is not worth doing here. What goes away is real anyway: enrolment no longer writes per-project names and lines into repositories, and nothing reads a project's row to learn how to start an agent.

**Alternatives**: a later migration dropping `workspace`, `session_ref` and `adapter_config` (rejected here; can follow by itself).

## R4. Node shape

**Decision**: One node per machine, with one loop per project in the record, sharing one table of running agents. On a machine with a broker, `serve --with-node` hosts them all, including projects reached by address. On a machine with none, `parley up` with no project does.

**Rationale**:
- **read**: `NodeCommand` already runs several loops over one shared table of residents (`Boards`, `TellJoinedAsync`, §11.7) inside `serve --with-node`.
- PR #103's `parley-node-<project>` gives one process per project. Two processes do not share that table, so a checkout in two projects could be started twice, or read as open outside Parley and never woken. #103 refused that case. FR-015 allows it, so the node must become one process.
- One process is one launch token per checkout (FR-011).

**Alternatives**: one node per project, with a refusal when a checkout spans them (rejected: contradicts FR-015).

## R5. The registry's file

**Decision**: `node.json` becomes the registry, with this machine's inclusions under each agent (`data-model.md`). No new file.

**Rationale**:
- It is already one file per machine, keyed by identity, with a lock, a watcher and a `PARLEY_NODE_CONFIG` seam.
- The node no longer reads repositories to learn names, which removes file I/O on someone else's repository from a node's path.
- All of a machine's facts about an agent are in one write, so no state can split across two files.

**Alternatives**: a separate registry file (rejected: two files that can disagree); a SQLite file (rejected: `Parley.Mcp` and `Parley.Setup` may not reach SQLite, enforced by `GraphTests`).

## R6. How an adapter finds who it is

**Decision**: The adapter finds `.mcp.json` from its working folder, reads `parleyAgentId`, and looks it up in the registry. The entry's `workspace` must equal the folder the file was found in, or the adapter takes no name and says why.

**Rationale**:
- Principle III needs the name fixed once, and never by a call. Inclusions can change while running (FR-012). The name cannot: a rename takes effect at the next start. A session that started with no name takes the first one the registry gives it (the owner, 2026-12-01).
- The workspace check stops a commit changing `parleyAgentId` to another agent's on this machine and taking that agent's name (SC-006).
- #103's `LocatedLaunch.Find` already has the hardening for the search: parents only inside a repository, and the off-machine walk before any open.

## R7. PR #103's parts

| Part | Decision |
|---|---|
| Smoke run (`[Slow]`, workflow, `scripts/test.ps1`, gate wording, `WaitingHookRunTests` fix) | **Own PR, first, off `main`.** It holds no shipped code, so it does not need to wait. Its gate change is a decision the owner should see by itself. It was kept in #103 before #103 was paused |
| `--keep-trying`, outage loop, HTTP/2 pings | Carried over by hand. No shape dependency |
| `JoinRequest.protocol_version` and its check | Carried over. Protocol 0.13 |
| `BrokerEndpoint.Read` tightening | Carried over |
| `--agent-only` install, node stop and start | Carried over, changed to one `parley-node` entry (R4) |
| `AutostartPlan` node entries, `autostart remove --all` | Carried over, changed the same way |
| Window (`this-machine`), reading the project from the seat, refusals at the door | Carried over |
| `LocatedLaunch.Find` | The search only |
| `parleyMachines`, `MachineBlocks`, `LaunchSettings`, `withdrawn`, `OthersHolding`, `AnswersHere`, the one-project refusal | **Not carried over** |

Carried over means copied and re-reviewed on the new branch, not merged. #103 is closed unmerged when 034 merges, and its round 5 findings on carried code are rechecked: the `IsAnOutage` and window paths in particular.

## R8. What must be settled during build

- **A line accepted for an agent on another machine.** "No surface writes for an agent whose machine is not this one" stands. So Auto Accept on the broker's machine cannot write `infra@server`'s line. It stays pending until someone accepts it on the server, through a surface reached over the tunnel. This matches main today, but it is the main path of the owner's example, so `quickstart.md` walks it.
- **Unmoved machines.** Between install and the move, agents on that machine are told they are not enrolled and have no Parley tools working. The owner chose this by choosing the command. The installer must say so plainly, and quickly enough that it is seen.

## R9. One process, several projects: stop, restart, kill, freeze and background work (T047a)

**Decision**: A freeze stays written to every including project's store together, by the surface, as `AgentFreezing` already
does (feature 041). The node does not hold a freeze of its own, and the registry entry does not carry one.

**Rationale**:
- The owner's answer to Q1 (2026-11-30) makes a freeze the agent's: one freeze halts it in every project, and nothing from any
  project starts it until the one unfreeze. Each broker already refuses to ask a node to start a frozen agent, at the one place
  it asks (`BrokerRuntime.Ask`), and keeps the freeze across its own restarts with `keep_frozen`. A freeze in every store that
  serves the agent therefore stops every start, with no new rule.
- A freeze in the registry, honoured by the node, would be a second record of one fact. It could be made only on the agent's
  own machine, so a person at the broker's machine could not freeze an agent on a tunnelled server, and the two records would
  disagree whenever one write failed.
- `AgentFreezing` finds the same agent in each project by its identity and the machine, never its name, and names any project
  it could not reach. SPEC §10.2 `freeze` and §14 now say the freeze is the agent's.

**What else was checked**:
- **Stop and restart** are commands to the one node process, which holds one table for every loop (`MachineNode`, and
  `serve --with-node`, which hosts the same loops). A stop asked in one project ends the one process, so the agent's work stops
  in every project. Both surfaces now say so before the person confirms (`StoppingWords.EveryProject`).
- **Restart reads the registry entry afresh**: the node reads the file again when it starts the new process, because the loop's
  copy is refreshed only when the names it announces change (`NodeStopTests.A_restart_starts_the_registry_entry_as_it_is_now`).
- **Kill** ends a process no node holds, so it is unchanged.
- **Background work** is reported by the one process to every loop sharing the table, so every project's broker shows it
  (`TheNodeReportsWhatAnAgentDoesOnItsOwnTests`), and `parley_describe_background` takes `project`.

**Known limit**: a surface freezes the agent in the projects it can reach. A project served on a third machine, which this
surface does not know, is not frozen by it. The agent's own node joins that project, so the agent can still be started there.
This was true before 034 for an agent in two deployments, and is recorded rather than fixed here.

## R10. The move, and its dry run on a copy of this machine (T051 to T057)

**Decision**: `parley enroll --move` plans for every checkout this machine's registry lists and changes nothing; `--apply`
does it. `parley enroll <folder> --move [--name <role>] [--apply]` does the same for one checkout, which is how a name is
chosen for a checkout whose entries named it differently, and how a checkout this machine never listed is moved. The plan
exits 3 when something needs moving, so the install scripts can tell without reading words. Both install scripts run that
command, the installed one, after the version check and before anything starts again.

**How it writes** (**read**, `Move.cs`): for one repository, under the root's lock, it holds the registry and then the file
with a shared handle (`ReadWrite` and `Delete` sharing, as every hold here is), after taking the registry's lock file
(`Enrolment.LockAsync`, the one exclusive open, which is what keeps every other writer out), decides again from what
the two hold, writes the registry by writing a sibling and replacing it, and then the file the same way. A move stopped
between the two is finished by a rerun: the file still names projects, the registry already holds them, and an inclusion
the registry holds is kept as it is, so nothing is doubled and a line accepted in between survives
(`TheMoveTests.A_move_killed_between_...`).

**What it refuses** (**read**, each guard mutated and watched failing): a file it cannot read; entries naming different
agents, until `--name`; an entry under a `parley-<project>` key that does not start the adapter; entries that differ in
more than their membership; a name a newer entry holds, naming the holder; two repositories claiming one name, both
stopped; an address for a project this machine describes at another; a client settings file that disables `parley`.
Permission rules naming old entries are reported and never edited.

**An address an old entry gives is asked before it is recorded** (review, lens 2, PR #122). FR-016 records an address
only once that broker's registry confirms it serves the project, and the move first carried an entry's `PARLEY_BROKER`
straight into the inclusion, so a pushed old-format file could add an off-machine broker through a bulk `--move --apply`.
The plan now says "will ask <address> whether it serves <project>". The apply asks each such broker by its person's seat
(`Registering.UnreachableAsync`, within its five seconds, all of a repository's at once) before it holds anything, and
records no inclusion for a project whose broker is unreachable or serves another. It says so, and gives
`parley enroll <folder> --into <project> --broker <address>` for once that broker serves it. The rest of the repository
still moves. The move also takes every `PARLEY_` setting but the responder out of the entry, in any case
(`PARLEY_WORKSPACE`, which every old entry carries, included), because the adapter refuses an entry that keeps one.

**Server approvals are renamed** (the owner, 2026-12-01: "yes"). Claude Code records which `.mcp.json` servers a person
approved, by name, in `enabledMcpjsonServers` and `disabledMcpjsonServers`, in the repository's
`.claude/settings.local.json` and in that folder's entry under `projects` in `~/.claude.json` (`CLAUDE_CONFIG_DIR`'s
`.claude.json` when set). After its entries, the move replaces each old name there with `parley` (`Move.Approvals.cs`), so
the person is not asked to approve a server they already approved. It never grants: `parley` is approved only where an
old name was, a refused old name leaves `parley` refused and wins over an approved one, and where `parley` is already in
either list only the old names go. Each file is edited in place, keeping unknown keys, byte-order mark and line endings,
and replaced whole by renaming a sibling over it. A file that cannot be read cleanly (over 1 MiB, not strict JSON, a
link, held, or two entries for the folder) is left as it is and said, in the plan and in the apply. The plan says each
change first. A failure here never fails the move: an approval left under an old name only means the person is asked once
more. Other settings files that approve servers by name are still reported, not edited, and a file disabling `parley`
itself still stops the move. Both paths are passed in, never read from the environment below `Program.cs`, so no test
reaches the real ones (`TheMoveTests`, `ApprovalRenamingTests`, each guard mutated and watched failing).

**One change outside the move**: `AgentsRegistry.EnrolRefusal` still refuses a line from before the move while the
checkout's file names projects, and no longer once it names none. That is a checkout another machine moved and this one
pulled (user story 5, scenario 5): nothing is left in the file to lose, and enrolling it again is how this machine rejoins.

**Run by hand, 2026-12-01 (T057), `--move` only.** This machine's registry was found through parley's own resolution
(`PARLEY_NODE_CONFIG`, which agreed with the default root) and read, never written. It, each listed checkout's `.mcp.json`
and `.claude/settings*.json`, the root's `project.json` files and the person's own `settings.json` were copied into a
temporary folder outside every repository, and the copied registry's workspaces were rewritten to point at the copies; a
check found none still pointing elsewhere. The plan ran from this branch's build with every `PARLEY_` variable cleared and
`CLAUDE_CONFIG_DIR` pointed at the copy. The copy was then deleted. The plan's output is kept outside the repository,
because it names the owner's projects and repositories.

- **measured**: 26 listed checkouts, every line from before the move. All 26 can move and none stops.
- **measured**: 14 server approvals to redo (`enabledMcpjsonServers` naming a `parley-<project>` entry), and no permission
  rule naming one: a plain text count of `mcp__parley-` across the 42 settings files copied found none, which agrees.
- **measured**: no old entry names a broker address, and every project named is one this machine describes.
- **Not run**: `--apply`, anywhere but the test fixtures. The apply on the live machine is the owner's.
