# Tasks: Project membership leaves the launch configuration

**Input**: `specs/034-membership-out-of-launch-config/` (spec, plan, research, data-model, contracts, quickstart)

**Tests**: Required. Principle "Probe; do not reason" and `quickstart.md` ask for them. Write each test first and watch it fail.

**Rules for every task**:
- A shell or test that could reach a broker sets `PARLEY_BROKER=http://127.0.0.1:1` and a temp `PARLEY_CONFIG` first. A test never calls a command that installs something.
- Scripted edits are for markdown only. Use Edit or Write on C#.
- Never `git checkout` over uncommitted work.
- Carried from #103 means copied by hand from branch `033-machine-blocks-in-launch-config` and reviewed again. It is never a merge.
- Leave `.claude/outbox/` and `specs/027-session-owned-delivery/` alone.

## Phase 1: Smoke run, its own PR (Setup)

**Purpose**: Under-five-minute run and the gate change, off `main`, with no shipped code. Decided in `research.md` R7.

- [X] T001 Create branch `smoke-run` off `main`; carry `[Slow]` from `tests/TestCategories.cs` and the attribute on each class marked in #103, under `tests/`
- [X] T002 Carry the smoke category and 300 s warning in `scripts/test.ps1`, and `scripts/pull-test-metrics.ps1`
- [X] T003 Carry `.github/workflows/smoke.yml` and the comments in `.github/workflows/nightly.yml` and `build.yml`
- [X] T004 Carry the piped-output hang fix in `tests/Parley.Mcp.Tests/WaitingHookRunTests.cs`, without tests that need #103's code
- [X] T005 Carry the gate wording in `review/README.md`, `CLAUDE.md` and `.specify/memory/constitution.md`
- [X] T006 Run `pwsh scripts/test.ps1 -Category Smoke`, confirm under 300 s, and confirm the same test count as `main` less `[Slow]`; open the PR; merge only with the owner's yes

## Phase 2: Small carried pieces, their own PR (Setup)

**Purpose**: Fixes that stand alone, off `main`, after Phase 1.

- [X] T007 Carry `BrokerEndpoint.Read`'s refusal of userinfo, path, query and fragment in `src/Parley.Core/BrokerEndpoint.cs`, with its tests
- [X] T008 Carry `--keep-trying`, `IsAnOutage` and `WaitOutAsync` in `src/Parley.Cli/NodeCommand.cs` and `src/Parley.Cli/Program.cs`, with `SilentRelay` tests from `tests/Parley.Cli.Tests/AMachineWithOnlyATunnelTests.cs`
- [X] T009 Carry HTTP/2 pings in `src/Parley.Server/ParleyServer.cs` and the node's channel in `src/Parley.Cli/Program.cs`
- [X] T010 Carry `JoinRequest.protocol_version` and its check in `proto/parley.proto` and `src/Parley.Server/NodesService.cs`, with protocol 0.13 in `src/Parley.Core/ProtocolVersion.cs`, `SPEC.md` §4.0 and §18, and a version bump in `Directory.Build.props`
- [X] T011 Mutate each carried guard so it still compiles, watch a test fail, restore, touch restored files; open the PR; merge only with the owner's yes

## Phase 3: Foundational: spec, then registry

**Purpose**: SPEC first (FR-024). No story can start until the registry reads and writes.

**⚠️ CRITICAL**: T012 to T015 are for the owner to read before T016.

- [X] T012 Rebase branch `034-membership-out-of-launch-config` on `main` after Phases 1 and 2, and commit the spec documents under `specs/034-membership-out-of-launch-config/`
- [X] T013 Rewrite `SPEC.md` §4.1, §4.1.1, §12 and §12.3, and add a section on the Agents registry and one adapter, keeping "the protocol has no concept of a project"; sweep so the new rule is the only statement
- [X] T014 Amend Principle III and the plugin boundary's rationale in `.specify/memory/constitution.md`, and the launch-key, `PARLEY_OWNS` and `.mcp.json` rules in `CLAUDE.md`
- [X] T015 Run `tests/Parley.Spec.Tests` and show the owner the SPEC diff
- [X] T016 Write failing tests for the shapes and rules in `data-model.md` in `tests/Parley.Cli.Tests/AgentsRegistryTests.cs`: duplicate names, hostile `projects` values, unknown members kept, an old line reads as not moved, no read of any repository file
- [X] T017 Change `src/Parley.Configuration/NodeCatalogue.cs` to the registry: `name`, `projects`, `owns`, `broker`, read through `StrictJson`; `Announceable(project)` reads only this file
- [X] T018 Add registry writes that edit an agent's fields in place under the exclusive hold: `src/Parley.Setup/AgentsRegistry.cs` (enrol, include, set a line, exclude, rename, forget), used by `Enrolment.AddAsync` and `EnrollCommand`; `Enrolment.List` removed; `tests/Parley.Cli.Tests/AgentsRegistryWritesTests.cs` holds the rules and scans that nothing else assigns a whole agent. `Unlist` stays for T042, which replaces it with `AgentsRegistry.Exclude`
- [X] T019 Reduce `src/Parley.Configuration/LaunchConfiguration.cs` to finding `.mcp.json` (`Find`, inside a repository only, each step opened through `LocalOpen`), reading `parleyAgentId` and detecting an old file (`IsOld`); `LaunchMembership` and `Enrolment.Claimants` removed, the registry refusing a name held on the machine instead; tests in `tests/Parley.Cli.Tests/ALaunchConfigurationSaysOnlyWhoItIsTests.cs`
- [X] T019a Bring the integration tests' fixtures to the registry shape. On 2026-11-30 the smoke run on this branch failed 62 tests (47 in `Parley.Cli.Tests`, 3 in `Parley.Headless.Tests`; Terminal and Web were not reached). Most write an old `node.json` line (`command` and `workspace`, no `name`), which T017's reader rightly reads as not moved: `NodeStopTests`, `StartByIdentityTests`, `ANodeReportsAWorkspaceGoneTests`, `NodeCatalogueTests` and the like. The rest expect re-enrolling under a new name to rename (`ProbeSeventeenTests`) or a second claim on one name to be written (`ProbeThirtyTwoTests`); 034 refuses both, so those tests change with T031. Tests for the refresh go with T028a. The branch is not green until this is done

**Checkpoint**: The registry holds everything FR-003 needs. Nothing reads it yet.

## Phase 4: User Story 1, one entry, every project (P1) 🎯 MVP

**Goal**: One adapter, one set of tools, several projects, and no project name in the repository.

**Independent Test**: `quickstart.md` §1 and §2.

- [X] T020 [US1] Write failing tests in `tests/Parley.Mcp.Tests/OneAdapterTests.cs` for FR-006 to FR-013: two loopback brokers, same exchange number in both, refusal naming both, one down, one retired, no project, a record change within a minute. The same-exchange-number and project-on-every-result tests are skipped until T025
- [X] T021 [US1] Change `src/Parley.Mcp/ServerOptions.cs` to find identity, then read name and inclusions from the registry, once; check the workspace (R6); refuse an old file with the move's command
- [X] T022 [US1] Add `src/Parley.Mcp/AdapterLinks.cs`, holding a `BrokerLink` per inclusion and polling the record through `reread`
- [X] T023 [US1] Change `src/Parley.Mcp/BrokerLink.cs` and `src/Parley.Mcp/Program.cs` so a retired agent stops one link rather than ending the process
- [X] T024 [US1] **By hand, stop-the-line**: with T021 to T023 and one tool, run a real client from a one-entry `.mcp.json`, interactive and node-started in stream-json mode, per `quickstart.md` §2. Record approvals, prompts and tool names in `research.md` R1. If a node-started agent has no tools, stop and tell the owner
- [X] T025 [US1] Add `project` and one link-choosing function to every tool in `src/Parley.Mcp/ParleyTools.cs`; every result and collected item names its project; add a source scan in `tests/Parley.Mcp.Tests` that every tool goes through that function
- [X] T025a [US1] Give `parley_read_exchange`, `parley_search_history`, `parley_describe_background` and `parley_propose_roadmap` (features 040, 043 and the roadmap) `project` through the same link-choosing function
- [X] T026 [P] [US1] Change counts to per project in `src/Parley.Mcp/ChannelNudges.cs`, and describe several projects in `src/Parley.Mcp/ParleyInstructions.cs`
- [X] T027 [US1] Change `parley_inbox` in `src/Parley.Mcp/ParleyTools.cs` to collect across links within one collection's limit, leaving the rest waiting and counted
- [X] T028 [US1] Make the attach report `owns` from the inclusion, and reattach one link when its line changes, in `src/Parley.Mcp/AdapterLinks.cs`
- [X] T028a [US1] Remove the restart after a first line is accepted automatically (owner, 2026-11-05): `RefreshAgent` in `proto/parley.proto`, `RequestRefresh` in `src/Parley.Server/NodesService.cs`, `RefreshAsync` in `src/Parley.Server/BrokerRuntime.cs` and its caller in `src/Parley.Cli/ServeCommand.cs`, the `Refresh` case in `src/Parley.Cli/NodeCommand.cs`, and `RefreshDueAsync` and `RefreshSentAsync` in `src/Parley.Store/OwnershipQuestionRepository.cs`, with `tests/Parley.Cli.Tests/NodeRefreshTests.cs` and `ARefreshedAgentIsGivenATurnTests.cs`. Keep the `restart_sent` and `refreshed_utc` columns, so no migration. The wire changes, so the protocol moves to 0.14 in `src/Parley.Core/ProtocolVersion.cs` and `SPEC.md` §18
- [X] T028b [US1] Move the protocol to 0.22, not 0.14 (main is at 0.21 since the rebase) (§14's mention of a refresh was removed in the rebase). Done at 0.22 on 2026-12-01; it moves to 0.23 if #119 takes 0.22 on `main` first
- [X] T029 [US1] Mutate the link choice, the ambiguity refusal, the workspace check and the old-file refusal; watch each fail; restore. Done 2026-12-01 against `OneAdapterTests`: choosing the first project for a named one failed 4, refusing only past 99 projects failed 2, skipping the workspace check failed 1, skipping the old-file refusal failed both of its cases, and comparing a link's project rather than its whole target (T028's reattach) failed both new line tests

## Phase 5: User Story 1a, enrol once (P1)

**Goal**: One registry, one name, adding to a project is a small separate act.

**Independent Test**: Spec's story 1a test.

- [x] T030 [US1a] Write failing tests in `tests/Parley.Cli.Tests/EnrolOnceTests.cs` for the six scenarios, and that enrolling and re-enrolling change no repository file beyond the first identity and entry
- [x] T031 [US1a] Rewrite `src/Parley.Setup/EnrollmentPlan.cs`, `src/Parley.Setup/EnrollCommand.cs`, `src/Parley.Setup/LaunchEntries.cs`, `src/Parley.Setup/EnrollmentEntry.cs` and `src/Parley.Setup/RepositoryProjects.cs` for `--name`, `--into`, `--leave`, `--rename` and `--forget`
- [x] T032 [US1a] Remove `src/Parley.Configuration/LaunchKey.cs` and every use of it, and `PARLEY_PROJECT` and `PARLEY_AGENT` from adapter launches, across `src/`
- [x] T033 [US1a] Change `src/Parley.Cli/Program.cs`'s usage and help for the new `enroll` grammar
- [x] T034 [P] [US1a] Change `src/Parley.Terminal/Adding.cs` and `src/Parley.Terminal/Onboarding.cs` to pick from the registry, with tests in `tests/Parley.Terminal.Tests`; hold screens to what is drawn; show an unusable registry entry (bad name, unmoved line, hand edit) as a row naming its identity and its problem, never drop it: `CatalogueJoinTests.A_catalogue_name_that_is_not_a_well_formed_agent_name_still_gets_a_row` and `InjectionTests.A_catalogue_name_somebody_hand_edited_cannot_repaint_it` are skipped until then (T019a)
- [x] T035 [P] [US1a] Change `src/Parley.Web/Pages/Projects/Enrol.cshtml.cs`, `Register.cshtml.cs` and `Agents.cshtml.cs` to pick from the registry, with tests in `tests/Parley.Web.Tests`, keeping `EveryActionHasADoorTests` and `FormBindingTests` green
- [x] T035a [US1a] On the web console's *All Agents* page (feature 042), offer each registered agent *Include in a project*, running the same enrolment as T031; and offer *Pick an agent already on this machine* on a project's Register panel. This is the selector the owner asked for on 2026-11-30

## Phase 6: User Story 2, a different job on each machine (P1)

**Goal**: Each machine has its own line, and the file never changes.

**Independent Test**: `quickstart.md` §3, steps 1 to 4.

- [x] T036 [US2] Write failing tests in `tests/Parley.Cli.Tests/TwoMachinesOneFileTests.cs`: two machine names, two roots, one file, byte-for-byte unchanged
- [x] T037 [US2] Change `src/Parley.Setup/OwnershipLine.cs` to write this machine's inclusion; no inclusion means not applied and says so; never write a repository file
- [x] T038 [US2] Change `src/Parley.Cli/ServeCommand.cs`, `src/Parley.Web/Pages/Projects/Act.cshtml.cs`, `src/Parley.Terminal/Ownership.cs` for that result, leaving another machine's line pending; carry the window paths (`this-machine`, `ForWritingAsync`, seat reading in `src/Parley.Setup/BrokerProject.cs`)
- [x] T039 [US2] Test SC-006 in `tests/Parley.Cli.Tests/ACommitChangesNothingTests.cs`: a file with `PARLEY_BROKER`, `PARLEY_PROJECT`, a `parley-acme` entry and another agent's `parleyAgentId` causes no connection and no name
- [x] T040 [US2] Mutate and watch: web accept through a window, another machine's agent in terminal withdraw (both survived mutation in #103 round 5)

## Phase 7: User Story 3, leaving a project on one machine (P1)

**Goal**: A withdrawal holds, whatever else happens.

**Independent Test**: `quickstart.md` §4, every step.

- [x] T041 [US3] Write failing tests in `tests/Parley.Cli.Tests/WithdrawalHoldsTests.cs`, one per scenario in `quickstart.md` §4 and each round 5 finding in `REVIEW-LEDGER.md`
- [x] T042 [US3] Change `src/Parley.Setup/Enrolment.cs` `WithdrawAsync` to remove one inclusion; remove `keptForAnother`, `remaining` and every shared-file inference; §4.1.1's purge and retire remain per project and untouched; replace `Unlist` with `AgentsRegistry.Exclude`, and refuse a forget while included (`AgentsRegistry.Forget`)
- [x] T043 [US3] Change `src/Parley.Terminal/Withdrawing.cs` and `src/Parley.Web/Pages/Projects/Act.cshtml.cs`, and test them, keeping `SurfaceTests`' one-file rules
- [x] T044 [US3] Confirm through a test that owed work stays open and flagged after a withdrawal (nothing times out); no new code expected
- [x] T045 [US3] Mutate each guard and watch; restore

## Phase 8: User Story 4, tunnel-only machine (P2)

**Goal**: One node, one process, and no broker of its own.

**Independent Test**: `quickstart.md` §5, steps 1 to 3.

- [x] T046 [US4] Write failing tests in `tests/Parley.Cli.Tests/OneNodePerMachineTests.cs`: a local project and one by address give one process and one launch token, reachable and woken in both
- [x] T047 [US4] Change `src/Parley.Cli/NodeCommand.cs` and `src/Parley.Cli/Program.cs` to one loop per project in the record, sharing one residents table; `parley up` with no project runs them all; `serve --with-node` includes those by address
- [x] T047a [US4] Make stop, restart, kill and freeze (features 038, 041) and background-work reports (039, 043) act on the one process every project shares: a freeze is the agent's, one for every project it is in (owner, 2026-11-30, plan.md Q1), and stop and restart reach every project and say so first; reword SPEC §14 and §10.2 `freeze`; `restart` reads the registry entry afresh
- [x] T048 [US4] Change `RepositoryProjects`-style lookups and `--broker` confirmation against `human-user@<project>` in `src/Parley.Setup/BrokerProject.cs`
- [x] T049 [US4] Carry autostart in `src/Parley.Setup/AutostartPlan.cs`, `src/Parley.Setup/ScheduledTasks.cs` and `src/Parley.Cli/AutostartCommand.cs`, changed to one `parley-node` entry
- [x] T050 [US4] Carry `--agent-only` and `-AgentOnly` in `install.sh` and `install.ps1`, changed the same way, and `autostart remove --all` in `reset.ps1` and `reset.sh`

## Phase 9: User Story 5, moving what exists (P2)

**Goal**: One command, then an install option, with nothing lost.

**Independent Test**: `quickstart.md` §6.

- [x] T051 [US5] Write failing tests in `tests/Parley.Cli.Tests/TheMoveTests.cs` for the fixture in `quickstart.md` §6, steps 1 to 6, including a kill between the two writes and row counts unchanged
- [x] T052 [US5] Add `src/Parley.Setup/Move.cs`: plan, apply, registry first then file, atomic, keeps byte-order mark, line endings, other servers and unknown keys; stops on different names until `--name`; scans `.claude/settings*.json` and reports old rules, never edits them; refuse, never resolve, a clash between an old line's name and one a newer entry already took: until the move, `AgentsRegistry` cannot see an old line's name (security review, 2026-11-30)
- [x] T053 [US5] Wire `parley enroll --move` and `--apply` in `src/Parley.Setup/EnrollCommand.cs` and `src/Parley.Cli/Program.cs`
- [x] T054 [US5] Add `-Migrate -Yes` to `install.ps1` and `--migrate --yes` to `install.sh`, running the installed `parley enroll --move` after the tools install and before the restart; with nobody to ask and no yes, show the plan and change nothing; a repository that fails does not stop the install
- [x] T055 [US5] Make a plain install on a machine with old entries say what to run, plainly, in `install.ps1` and `install.sh`
- [x] T056 [US5] Add a test that reads each script and holds both to the same option names and to calling the one command; no test runs an install
- [x] T057 [US5] **By hand**: `--move` only, on a copy of the owner's real `node.json` and repositories, and show the owner the plan. Not `--apply` on the live machine

## Phase 10: Polish: plugin and documents

- [x] T058 [P] Change `plugins/parley/hooks/parley_waiting.py` to ask `parley waiting` by identity rather than reading `.mcp.json`, with `tests/Parley.Mcp.Tests/WaitingHookRunTests.cs`
- [x] T059 [P] Change `plugins/parley/commands/*.md` and `plugins/parley/skills/parley-operator/SKILL.md` to the new rule and the new commands
- [x] T060 [P] Rewrite `docs/launch-configuration.md`, `docs/configuration.md`, `docs/operating.md`, `docs/claude-code.md` and `docs/faq.md`, with an upgrade guide covering the move, the install option, and re-allowing tools (FR-024a)
- [x] T061 [P] Document the commands and install options in `README.md`, which must stand alone with no spec section references
- [x] T062 Add `tests/Parley.Cli.Tests/CommandsAreDocumentedTests.cs`, holding that each command and install option exists and is documented, in both directions (FR-024a)
- [x] T063 Sweep `src`, `docs`, `plugins`, `README.md`, `CLAUDE.md` and `SPEC.md` for `parley-<project>`, `PARLEY_PROJECT`, `PARLEY_AGENT`, launch key, and the old rule's wording, so that the new rule is the only statement; and give SPEC §10.1's operation table `project` on every operation, with the refusals (`project is required: this agent is in acme and beta`), and how one collection takes one project's mail and counts the rest (`messages_waiting_in`), which the owner is asked to confirm
- [x] T064 Bump `VersionPrefix` in `Directory.Build.props` and the state line in `CLAUDE.md`; update `.specify/feature.json`
- [x] T065 Run `pwsh scripts/test.ps1 -Category Smoke`, then Linux in a container. Done 2026-12-01 at `070bff6f`, every
  `PARLEY_` variable cleared and `PARLEY_BROKER` at a dead loopback port. Windows: unit 1667 (1657 passed, 10 skipped);
  integration with `[Slow]`, Headless 61, Mcp 321, Cli 1330, none failed. Linux (podman, `git archive`): unit tests in
  every project pass; integration Headless 61 and Mcp 321 pass, Cli 1330 with one failure,
  `AKillEndsTheWholeTreeTests.What_the_left_process_started_is_ended_with_it`, which also fails 3 of 3 on `origin/main`
  (`59c799ed`) in the same container, so it is not 034's and is left for its own fix

## Phase 11: Review and merge

- [ ] T066 **By hand** on a throwaway machine or container: `quickstart.md` §5 step 4 and §6 step 7. On a real second machine: §3 step 5. Record what ran and what did not in the PR
- [ ] T066a **By hand, remote testing** with a real second machine over a real ssh tunnel, as #105 was only tested on one machine through a loopback relay. Check that `parley up --keep-trying` waits for a tunnel that comes up later, rejoins after the tunnel drops, and notices a far end that dies with its sockets still open, on both sides; that a node on another protocol version is refused; and that an agent-only machine with no broker of its own works through the tunnel. Record what ran and what did not in the PR
- [ ] T067 Run the review gate as the owner directs, with the safety brief from `review-probes-must-not-reach-the-live-broker`. Record runs in `REVIEW-LEDGER.md`
- [ ] T068 Add the `full-tests` label for a full CI run on the final commit; confirm smoke on the merging commit; run the hygiene check, including untracked files
- [ ] T069 Ask the owner to merge. After merge, close #103 unmerged with a pointer to this feature, and the owner runs the move on the live machine

## Dependencies & Execution Order

- **Phase 1** then **Phase 2**: separate PRs off `main`. Neither depends on this feature.
- **Phase 3** comes next. T015's owner read comes before T016.
- **US1 (Phase 4)** blocks everything after it. **T024 can stop the design.**
- **US1a (Phase 5)** follows US1, as enrolment writes what the adapter reads.
- **US2**, **US3** and **US4** follow US1a, and can go in any order. They share `Enrolment.cs` and `NodeCommand.cs`, so work them one at a time.
- **US5** follows them, because the move writes the final shape.
- **Polish** follows US5. T066 to T069 are last.
- No working state exists between T021 and T053 on a real machine, so Phases 3 to 9 land in one PR.

## Parallel Example

```text
T026 (ChannelNudges, ParleyInstructions) beside T025
T034 (terminal) beside T035 (web)
T058, T059, T060 and T061 together
```

## Implementation Strategy

Phases 1 and 2 ship real value early. US1 with T024 is the point of highest risk, and it comes first by design: if a node-started agent cannot load one entry, the owner hears about it before the rest is built. The MVP is Phases 3 to 5 and 7 on one machine. US4 and US5 complete it for real use.
