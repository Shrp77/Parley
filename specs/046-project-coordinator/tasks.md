# Tasks: Project coordinator (scope 1)

**Input**: `specs/046-project-coordinator/` (spec, plan, research, data-model, contracts/operations.md)
**Tests**: required. The repository's gates need a test for every constraint (constitution V) and every surface rule.

## Phase 1: Setup

- [x] T001 Bump `VersionPrefix` to 0.69.0 in Directory.Build.props; protocol 0.25 and schema 12 where the build records them (grep `0.24` and `SchemaVersion`)
- [x] T002 Update CLAUDE.md State (version, protocol, schema, feature 046 line) and README's version mentions

## Phase 2: Foundational (blocks every story)

- [x] T003 Write src/Parley.Store/Migrations/012_project_coordinator.sql: `coordinator`, `roadmap_checks`, `roadmap_check_asked`, triggers (not person/Parley, merged once), per data-model.md
- [x] T004 [P] Store tests for each constraint and trigger in tests/Parley.Store.Tests/ProjectCoordinatorSchemaTests.cs, and the migration upgrading a schema-11 store with rows kept
- [x] T005 [P] src/Parley.Store/CoordinatorRepository.cs: get, set (replace), clear
- [x] T006 [P] src/Parley.Store/RoadmapCheckRepository.cs: record a check with its asked exchanges, what it still waits on (open and not retired), its answers in order, mark merged, record a problem
- [x] T007 Move the words: `CheckModel.Words`/`Items`/`ItemsHeading` and `MergeModel.Words` into src/Parley.Core/RoadmapCheckWords.cs (opening only, answers appended separately), and Quoting.Of's body into src/Parley.Core/AnswerQuoting.cs; Parley.Web and Parley.Client call them; existing tests pass unchanged
- [x] T008 proto/parley.proto: Operators `Coordinator`, `SetCoordinator`, `BeginRoadmapCheck`, `MergeCheckNow`; `coordinator` flag on registry rows
- [x] T009 src/Parley.Client/BrokerClient.cs: the four operations

## Phase 3: User Story 1 — name a coordinator (P1)

- [x] T010 [US1] OperatorConsole.SetCoordinator / Coordinator with refusals (person, Parley, not active) in src/Parley.Broker/OperatorConsole.cs; server handlers in src/Parley.Server
- [x] T011 [US1] Clear the coordinator inside retire and purge (src/Parley.Broker, the withdrawal path); reinstating does not restore
- [x] T012 [P] [US1] Broker tests in tests/Parley.Broker.Tests/CoordinatorTests.cs; server test over loopback in tests/Parley.Server.Tests
- [x] T013 [US1] Web: Make coordinator / Stop being coordinator on src/Parley.Web/Pages/Projects/Agent.cshtml(.cs) (POST to itself, [FromForm], described on GET), a mark on rows in Pages/Projects/Agents and All Agents
- [x] T014 [US1] Terminal: an Alt-key command on an agent's row in src/Parley.Terminal/ShellCommands.cs and its table; the coordinator mark in the agents list
- [x] T015 [P] [US1] Web and terminal tests (door, form binding, drawn mark, key table)
- [x] T016 [US1] Test that no `Agents` operation reads the coordinator (SC-004) in tests/Parley.Broker.Tests/SurfaceBoundaryTests.cs or beside it

## Phase 4: User Story 2 — the check merges by itself (P1)

- [x] T017 [US2] OperatorConsole.BeginRoadmapCheck: validate each exchange is the person's open Request to that agent in that conversation; store; merge at once if nothing is waited on
- [x] T018 [US2] Broker.TryMergeCheckAsync(conversation, tx): called after a Result to the person, after close_request, after retire and purge; opens the Request from the person's seat to the coordinator with responder `parley-merge`, payload opening + quoted answers; records `merged_exchange` or `merge_problem`; never costs the triggering act
- [x] T019 [US2] OperatorConsole.MergeCheckNow: same, naming who has not answered
- [x] T020 [P] [US2] Broker tests: last Result merges once; twice-read merges once; closed request and retired agent stop the wait; early merge names the missing; merge off sends nothing; too long records a problem and keeps the Result
- [x] T021 [US2] Web Check page: merge switch (on when a coordinator exists), the opening words shown, BeginRoadmapCheck after the sends; with no coordinator, today's page
- [x] T022 [US2] Terminal: *Ask the agents how it stands* on a roadmap (new src/Parley.Terminal/Checking.cs, a TableDialog), the words shown, the switch
- [x] T023 [P] [US2] Server test over loopback: a full check with three agents ends with one merge Request to the coordinator; web and terminal tests for the switch and words

## Phase 5: User Story 3 — Merge page picks the coordinator (P2)

- [x] T024 [US3] src/Parley.Web/Pages/Roadmaps/Merge.cshtml(.cs): coordinator picked first; Merge now (MergeCheckNow) when the check is recorded with the merge on; the check's state (waiting, merged at #N, ready with reason)
- [x] T025 [US3] Terminal: *Merge the answers* from the check, coordinator picked first, Merge now
- [x] T026 [P] [US3] Tests for both

## Phase 6: User Story 4 — when the coordinator cannot merge (P2)

- [x] T027 [US4] The roadmap page and conversation page say "Ready to merge by hand" with the reason when a check is due and not merged; terminal says the same in the roadmap view
- [x] T028 [P] [US4] Tests: coordinator retired mid-check; frozen coordinator still sent; no coordinator

## Phase 7: Polish

- [x] T029 SPEC.md: §5.7 (coordinator, recorded check, automatic merge, the reduction of FR-016), §10.2 (four operations), §16 (the reduction), the schema section (012), glossary entry *Coordinator*
- [x] T030 docs/ and plugins/parley README where they describe roadmap checks; MCP instructions unchanged (no agent tool)
- [x] T031 Screenshots round tools/Parley.Screens/rounds/046-coordinator/ (check page with the switch, agent page, merge page states)
- [x] T032 `dotnet build`, `pwsh scripts/test.ps1`, then `-Category Smoke`; hygiene grep on new files
- [x] T033 Three reviewers (correctness and concurrency, security and data integrity, API surface and maintainability); fix findings

## Dependencies

Phase 2 before all stories. US1 before US2 (the merge needs a coordinator). US3 and US4 after US2. Polish last.

## Parallel

T004–T006 together; T012, T015, T016 together; T020 and T023 together.

## MVP

US1 + US2: the person names a coordinator and a check merges by itself.

## Notes from the build

- T008: registry rows carry no coordinator flag; surfaces read `coordinator()` beside the registry. Two more operations
  than planned: `roadmap_check(conversation)`, how one check stands, and `roadmap_checks(roadmap)`, every recorded check of
  a roadmap, so surfaces never find checks by a conversation's name (review of 4942a6e1).
- T010, T017-T019: `begin_roadmap_check` and `merge_check_now` are `OperatorConsole` methods over an internal
  `CheckMerger`, on a console that carries the broker's options (`BrokerRuntime.UseConsoleAsync`).
- T013, T014: the coordinator is marked on All Agents' rows (after 047 merged) and in the terminal's agents list, on the
  agent's page, and on the roadmap and Merge pages. Retire and purge say when the agent is the coordinator.
- T022: the terminal shows the merge's words before a check is sent, as the web page does.
- T024: a merge sent by hand is the person's own Request and does not mark the check merged (the broker would have to
  read its words to tell); the Merge page says the automatic merge still goes, and never quotes a Result on a merge.
- T025: the terminal's *Merge* lists every recorded check with how it stands, and offers Merge now on the newest; merging
  by hand with an agent picked is the web console's Merge page.
- T029: the reduction (answers quoted unseen) is recorded in §5.7 beside the rule it reduces; §11.3 gains `parley:merge`.
