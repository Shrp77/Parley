# Tasks: Archive, restore and delete a roadmap

**Input**: [plan.md](plan.md), [spec.md](spec.md), [data-model.md](data-model.md), [contracts/operators.md](contracts/operators.md)

## Phase 1: Foundation (blocks every story)

- [ ] T001 Migration `src/Parley.Store/Migrations/013_roadmap_archive.sql`: `roadmaps.archived_utc`,
  `deleted_roadmap_numbers`, trigger refusing a deleted number.
- [ ] T002 [P] `Parley.Core`: `RoadmapSummary` and `Roadmap` gain `ArchivedUtc`; `IParleyBrokerClient` gains
  `ListRoadmapsAsync(archived)`, `ArchiveRoadmapAsync`, `RestoreRoadmapAsync`, `DeleteRoadmapAsync`.
- [ ] T003 `RoadmapRepository`: list switch, `ArchiveAsync`, `RestoreAsync`, `DeleteAsync`; number from both tables;
  `EditAsync` and `ConfirmAsync` refuse an archived roadmap. `RoadmapCheckRepository.BeginAsync` refuses one.
- [ ] T004 `OperatorConsole`: the three operations and the switch.
- [ ] T005 `proto/parley.proto`, `OperatorsService`, `BrokerClient`: wire and client.
- [ ] T006 Store and broker tests: archive hides, restore restores exactly, delete keeps conversations, number never
  reused, refusals (archived twice, restore not archived, delete not archived, wrong revision, wrong title, edit/confirm/
  check on archived), delete with a check record. `SurfaceBoundaryTests`, `AgentsCannotChangeARoadmapTests` updated.
- [ ] T007 Server test over the wire: archive, list, restore, delete.

## Phase 2: User Story 1 - Archive (P1)

- [ ] T010 [US1] Web: Archive on the Roadmap page (confirm step, posts to its own page), refused message shown.
- [ ] T011 [US1] Terminal: Archive in `PlanView` (Alt key from its table, confirm prompt).
- [ ] T012 [US1] Surface tests (web fake `RoadmapConsole`, terminal).

## Phase 3: User Story 2 - Restore (P2)

- [ ] T020 [US2] Web: *Archived* list on Roadmaps index; archived roadmap read-only with Restore.
- [ ] T021 [US2] Terminal: archived roadmaps reachable from the Roadmaps pane; Restore.
- [ ] T022 [US2] Tests.

## Phase 4: User Story 3 - Delete (P3)

- [ ] T030 [US3] Web: Delete page, description (what goes, what stays, unsent merges named) and title typed.
- [ ] T031 [US3] Terminal: Delete with the title typed, in one file (destructive-act rule, `SurfaceTests`).
- [ ] T032 [US3] Tests, `EveryActionHasADoorTests`, `DriftTests` green.

## Phase 5: Polish

- [ ] T040 SPEC.md §5.7, §9.2 schema, §9.4, §10.2; protocol 0.26, schema 13.
- [ ] T041 `VersionPrefix` 0.70.0; CLAUDE.md State; feature 027's plan note (migration 014).
- [ ] T042 Unit and smoke runs green; docs (README, docs/) brought up to date.
