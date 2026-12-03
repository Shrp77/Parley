# Implementation Plan: Project coordinator (scope 1)

**Branch**: `046-project-coordinator` | **Date**: 2026-12-03 | **Spec**: [spec.md](spec.md)
**Input**: Feature specification from `specs/046-project-coordinator/spec.md`

## Summary

The person names one agent per project as its coordinator. A roadmap check the person sends with the merge on is
recorded by the broker, with the merge words the person saw. When the last agent asked has answered, been retired, or
had its request closed by the person, the broker opens one Request from the person's seat to the coordinator, in the
check's conversation. The Request is those words followed by every answer quoted. This happens in the transaction that
closed the last request, so it does not depend on the console being open. The coordinator proposes a revision with
`propose_roadmap`, and the person decides it as every proposal is decided. The coordinator gets no operation and no
permission. The terminal gains the roadmap check, the merge and naming the coordinator, because every operator
operation is on both surfaces (`DriftTests`).

## Technical Context

**Language/Version**: C# on .NET 10, as the rest of the repository.
**Primary Dependencies**: none new. Dapper and SQLite (store), gRPC (transport), Razor Pages (web), Terminal.Gui v2.
**Storage**: the project's broker store. Migration `012_project_coordinator.sql`. Feature 027 moves to 013.
**Testing**: xUnit v3 on Microsoft.Testing.Platform. Store tests for the constraints, broker tests for the merge,
server tests over a loopback socket, web and terminal tests for the surfaces.
**Target Platform**: Windows, Linux, macOS.
**Project Type**: broker, protocol and two operator surfaces.
**Performance Goals**: the merge adds at most one read of the check's open requests to a Result's transaction, and only
in a conversation that has a check record.
**Constraints**: message hard limit (512,000 characters) applies to the merge Request. A merge that cannot be opened
never costs the Result that triggered it (as to-dos, feature 045).
**Scale/Scope**: about 30 agents per project. One coordinator per project.

## Constitution Check

| Principle | How the design holds it |
|---|---|
| I. The specification is the product | SPEC.md §5.7, §10.2 and the schema are changed in the same change as the code (task list). |
| II. No agent has authority over another | The coordinator gains no tool and no operation. Its only difference is that a Request reaches it. `SurfaceBoundaryTests` and `AgentsCannotSetTheirOwnLineTests` stay as they are; a new test lists agent operations and finds none that reads the coordinator (SC-004). |
| II. A roadmap is the person's | Nothing changes a roadmap. The coordinator proposes; the person confirms. |
| II. The facilitator | Not involved. The merge is the person's Request, from the person's seat, authorised when they sent the check. Parley sends nothing. |
| IV. Terseness | The merge is a message like any other and is refused whole above the hard limit. Refusal is recorded on the check and shown. |
| IV. Recorded reductions | FR-016: the answers are quoted without the person seeing them first. Recorded in SPEC.md §5.7 and §16 as a reduction, decided by the owner on 2026-12-03. |
| V. Invariants live in storage | At most one coordinator (a single-row table). The coordinator is never the person or Parley (trigger). A check is merged at most once (trigger refuses a second write). |

No violation needs justifying.

## Project Structure

### Documentation (this feature)

```text
specs/046-project-coordinator/
├── spec.md
├── plan.md
├── research.md
├── data-model.md
├── quickstart.md
├── contracts/operations.md
└── tasks.md            (next: /speckit-tasks)
```

### Source Code

```text
src/Parley.Store/Migrations/012_project_coordinator.sql   tables, constraints, triggers
src/Parley.Store/CoordinatorRepository.cs                 read, set, clear
src/Parley.Store/RoadmapCheckRepository.cs                record a check, what it still waits on, mark merged
src/Parley.Core/RoadmapCheckWords.cs                      the check and merge words, moved out of Parley.Web
src/Parley.Core/AnswerQuoting.cs                          Quoting.Of's body, so the broker quotes as the surfaces do
src/Parley.Broker/OperatorConsole.cs                      SetCoordinator, Coordinator, BeginRoadmapCheck, MergeCheckNow
src/Parley.Broker/Broker.cs                               TryMergeCheckAsync after a Result, a close and a withdrawal
src/Parley.Broker/AgentWithdrawal path                    clears the coordinator when it is retired or purged
proto/parley.proto                                         four Operators RPCs, a coordinator flag on registry rows
src/Parley.Client/BrokerClient.cs                         the four operations
src/Parley.Web/Pages/Roadmaps/Check.cshtml(.cs)           merge switch and words, records the check
src/Parley.Web/Pages/Roadmaps/Merge.cshtml(.cs)           coordinator picked first, Merge now, merge state
src/Parley.Web/Pages/Projects/Agent.cshtml(.cs)           Make coordinator / Stop being coordinator
src/Parley.Web/Pages/Index + Projects/Agents              a mark on the coordinator's row
src/Parley.Terminal/PlanView.cs, Checking.cs (new)        roadmap check, merge, merge now
src/Parley.Terminal/ShellCommands.cs                      Alt key for coordinator on an agent's row
SPEC.md                                                    §5.7, §10.2, §16, schema, glossary
```

**Structure Decision**: the existing projects. No new project. The words move to Parley.Core so the broker can write
the merge without reaching Parley.Client (Core has no I/O, and these are pure string builders).

## Phases

- **Phase 0** (research.md): the open questions from the spec, each settled.
- **Phase 1** (data-model.md, contracts/operations.md, quickstart.md): tables, operations and a walk-through.
- **Phase 2** (/speckit-tasks): store, broker, transport, web, terminal, SPEC, docs, version 0.69.0, protocol 0.25,
  schema 12.

## Complexity Tracking

| Addition | Why it is needed | Simpler alternative rejected because |
|---|---|---|
| Terminal roadmap check and merge | `DriftTests`: every operator operation on both surfaces, and recording a check is an operator operation. | Recording the check from the conversation name would let any agent open `roadmap-N-check-…` and have the broker send the person's words on its own timing. A name is never authority. |
| Words moved to Parley.Core | The broker writes the merge when no console is open (FR-011). | The console sending it would make the merge depend on the console being up. |
