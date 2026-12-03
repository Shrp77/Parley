# Tasks: Project coordinator (scope 1)

**Input**: `specs/046-project-coordinator/` (spec, plan, research, data-model, contracts/operations.md)
**Tests**: required. The repository's gates need a test for every constraint (constitution V) and every surface rule.

## Phase 1: Setup

- [ ] T001 Bump `VersionPrefix` to 0.69.0 in Directory.Build.props; protocol 0.25 and schema 12 where the build records them (grep `0.24` and `SchemaVersion`)
- [ ] T002 Update CLAUDE.md State (version, protocol, schema, feature 046 line) and README's version mentions

## Phase 2: Foundational (blocks every story)

- [ ] T003 Write src/Parley.Store/Migrations/012_project_coordinator.sql: `coordinator`, `roadmap_checks`, `roadmap_check_asked`, triggers (not person/Parley, merged once), per data-model.md
- [ ] T004 [P] Store tests for each constraint and trigger in tests/Parley.Store.Tests/ProjectCoordinatorSchemaTests.cs, and the migration upgrading a schema-11 store with rows kept
- [ ] T005 [P] src/Parley.Store/CoordinatorRepository.cs: get, set (replace), clear
- [ ] T006 [P] src/Parley.Store/RoadmapCheckRepository.cs: record a check with its asked exchanges, what it still waits on (open and not retired), its answers in order, mark merged, record a problem
- [ ] T007 Move the words: `CheckModel.Words`/`Items`/`ItemsHeading` and `MergeModel.Words` into src/Parley.Core/RoadmapCheckWords.cs (opening only, answers appended separately), and Quoting.Of's body into src/Parley.Core/AnswerQuoting.cs; Parley.Web and Parley.Client call them; existing tests pass unchanged
- [ ] T008 proto/parley.proto: Operators `Coordinator`, `SetCoordinator`, `BeginRoadmapCheck`, `MergeCheckNow`; `coordinator` flag on registry rows
- [ ] T009 src/Parley.Client/BrokerClient.cs: the four operations

## Phase 3: User Story 1 — name a coordinator (P1)

- [ ] T010 [US1] OperatorConsole.SetCoordinator / Coordinator with refusals (person, Parley, not active) in src/Parley.Broker/OperatorConsole.cs; server handlers in src/Parley.Server
- [ ] T011 [US1] Clear the coordinator inside retire and purge (src/Parley.Broker, the withdrawal path); reinstating does not restore
- [ ] T012 [P] [US1] Broker tests in tests/Parley.Broker.Tests/CoordinatorTests.cs; server test over loopback in tests/Parley.Server.Tests
- [ ] T013 [US1] Web: Make coordinator / Stop being coordinator on src/Parley.Web/Pages/Projects/Agent.cshtml(.cs) (POST to itself, [FromForm], described on GET), a mark on rows in Pages/Projects/Agents and All Agents
- [ ] T014 [US1] Terminal: an Alt-key command on an agent's row in src/Parley.Terminal/ShellCommands.cs and its table; the coordinator mark in the agents list
- [ ] T015 [P] [US1] Web and terminal tests (door, form binding, drawn mark, key table)
- [ ] T016 [US1] Test that no `Agents` operation reads the coordinator (SC-004) in tests/Parley.Broker.Tests/SurfaceBoundaryTests.cs or beside it

## Phase 4: User Story 2 — the check merges by itself (P1)

- [ ] T017 [US2] OperatorConsole.BeginRoadmapCheck: validate each exchange is the person's open Request to that agent in that conversation; store; merge at once if nothing is waited on
- [ ] T018 [US2] Broker.TryMergeCheckAsync(conversation, tx): called after a Result to the person, after close_request, after retire and purge; opens the Request from the person's seat to the coordinator with responder `parley-merge`, payload opening + quoted answers; records `merged_exchange` or `merge_problem`; never costs the triggering act
- [ ] T019 [US2] OperatorConsole.MergeCheckNow: same, naming who has not answered
- [ ] T020 [P] [US2] Broker tests: last Result merges once; twice-read merges once; closed request and retired agent stop the wait; early merge names the missing; merge off sends nothing; too long records a problem and keeps the Result
- [ ] T021 [US2] Web Check page: merge switch (on when a coordinator exists), the opening words shown, BeginRoadmapCheck after the sends; with no coordinator, today's page
- [ ] T022 [US2] Terminal: *Ask the agents how it stands* on a roadmap (new src/Parley.Terminal/Checking.cs, a TableDialog), the words shown, the switch
- [ ] T023 [P] [US2] Server test over loopback: a full check with three agents ends with one merge Request to the coordinator; web and terminal tests for the switch and words

## Phase 5: User Story 3 — Merge page picks the coordinator (P2)

- [ ] T024 [US3] src/Parley.Web/Pages/Roadmaps/Merge.cshtml(.cs): coordinator picked first; Merge now (MergeCheckNow) when the check is recorded with the merge on; the check's state (waiting, merged at #N, ready with reason)
- [ ] T025 [US3] Terminal: *Merge the answers* from the check, coordinator picked first, Merge now
- [ ] T026 [P] [US3] Tests for both

## Phase 6: User Story 4 — when the coordinator cannot merge (P2)

- [ ] T027 [US4] The roadmap page and conversation page say "Ready to merge by hand" with the reason when a check is due and not merged; terminal says the same in the roadmap view
- [ ] T028 [P] [US4] Tests: coordinator retired mid-check; frozen coordinator still sent; no coordinator

## Phase 7: Polish

- [ ] T029 SPEC.md: §5.7 (coordinator, recorded check, automatic merge, the reduction of FR-016), §10.2 (four operations), §16 (the reduction), the schema section (012), glossary entry *Coordinator*
- [ ] T030 docs/ and plugins/parley README where they describe roadmap checks; MCP instructions unchanged (no agent tool)
- [ ] T031 Screenshots round tools/Parley.Screens/rounds/046-coordinator/ (check page with the switch, agent page, merge page states)
- [ ] T032 `dotnet build`, `pwsh scripts/test.ps1`, then `-Category Smoke`; hygiene grep on new files
- [ ] T033 Three reviewers (correctness and concurrency, security and data integrity, API surface and maintainability); fix findings

## Dependencies

Phase 2 before all stories. US1 before US2 (the merge needs a coordinator). US3 and US4 after US2. Polish last.

## Parallel

T004–T006 together; T012, T015, T016 together; T020 and T023 together.

## MVP

US1 + US2: the person names a coordinator and a check merges by itself.
