# Implementation Plan: Archive, restore and delete a roadmap

**Branch**: `048-archive-roadmaps` | **Date**: 2026-12-03 | **Spec**: [spec.md](spec.md)
**Input**: Feature specification from `specs/048-archive-roadmaps/spec.md`

## Summary

The person can archive a confirmed roadmap, restore it, and delete an archived one for good. Archiving sets one
column; restoring clears it; deleting removes the roadmap, its items and its check records in one transaction and
writes its number to a table of deleted numbers, so that `MAX(number) + 1` never hands it out again. Three operator
operations (`archive_roadmap`, `restore_roadmap`, `delete_roadmap`) and an `archived` switch on `roadmaps()`. Edit,
confirm-as-revision and `begin_roadmap_check` refuse an archived roadmap. Both surfaces get Archive and Restore as
one act each and Delete behind the roadmap's title typed. No agent operation changes.

## Technical Context

**Language/Version**: C# on .NET 10
**Primary Dependencies**: Dapper over Microsoft.Data.Sqlite; gRPC (proto/parley.proto); Terminal.Gui v2; Razor Pages
**Storage**: SQLite, migration `013_roadmap_archive.sql` (schema 13)
**Testing**: xUnit v3 on Microsoft.Testing.Platform, `scripts/test.ps1`
**Target Platform**: Windows, Linux, macOS
**Project Type**: broker, operator surfaces (terminal and web)
**Performance Goals**: none new; one indexed column read on every roadmap list
**Constraints**: schema 1 frozen; every schema change a migration that keeps rows; wire changes freely
**Scale/Scope**: three operations, one list switch, one migration, two surfaces

## Constitution Check

- **II. A roadmap is the person's.** All three operations are operator operations on `OperatorConsole` and the
  `Operators` service. None is on `Broker` or `Agents`; `SurfaceBoundaryTests` and `AgentsCannotChangeARoadmapTests`
  name them. Pass.
- **The facilitator adds who asks, never what asking can do.** It gains nothing. Pass.
- **Destructive acts need a description plus a deliberate act.** Delete takes a description and the title typed; the
  broker also compares the typed title, so a surface that forgets cannot delete. Archive is undone by Restore and is one
  act. Pass.
- **Keep the store.** New migration; no row lost; deleting is the person's act only. Pass.
- **Every operator operation on both surfaces.** `DriftTests` will fail until both bind the three. Pass by design.

## Project Structure

### Documentation (this feature)

```text
specs/048-archive-roadmaps/
├── plan.md
├── research.md
├── data-model.md
├── quickstart.md
├── contracts/operators.md
└── tasks.md
```

### Source Code (repository root)

```text
src/Parley.Store/Migrations/013_roadmap_archive.sql   archived_utc column, deleted_roadmap_numbers table
src/Parley.Store/RoadmapRepository.cs                 Archive/Restore/Delete; refusals in Edit, Confirm; list switch
src/Parley.Store/RoadmapCheckRepository.cs            begin refuses an archived roadmap
src/Parley.Core/                                      RoadmapSummary/Roadmap gain ArchivedUtc; IParleyBrokerClient +3
src/Parley.Broker/OperatorConsole.cs                  three operations, list switch
proto/parley.proto                                    RoadmapsRequest, three rpcs, archived_utc fields
src/Parley.Server/OperatorsService.cs                 three handlers
src/Parley.Client/BrokerClient.cs                     three calls, list switch
src/Parley.Terminal/                                  Archive/Restore on the roadmap view; Archived list; Delete with typed title
src/Parley.Web/Pages/Roadmaps/                        Archive/Restore on Roadmap page; Archived list on Index; Delete page
SPEC.md                                               §5.7, §9.2 schema, §9.4, §10.2
```

**Structure Decision**: existing layout; no new project.

## Complexity Tracking

None.
