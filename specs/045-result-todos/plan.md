# Implementation Plan: A Result can hand the person things to do

**Branch**: `045-result-todos` (from `main` at 0.66.0, protocol 0.22) | **Date**: 2026-12-01 | **Spec**: [spec.md](spec.md)
**Input**: Feature specification from `specs/045-result-todos/spec.md`

## Summary

`parley_result` takes an optional `todos`: lines the person must act on. From [research.md](research.md):

1. **A to-do is an ordinary exchange** (R1): agent to person, owed by the person, its Request's ask the line, opened in
   the Result's own transaction, in the Result's conversation. No new table and no migration.
2. **It is recognised by its group** (R2): `request_group = 'todo-<N>'`, N the exchange the Result closed. The broker
   writes the group and no agent can set one, so nothing is read from a payload. A role's group is 16 hex digits, so the
   two never meet; the role count and role line skip to-do groups.
3. **Limits** (R3): at most 10 a Result, each at most 300 characters, one line by the ownership line's character rule.
   Anything wrong refuses the whole Result. A duplicate line is opened once; one already open is named, not reopened.
4. **Marking done is a Result from the person** (R4): outcome `done`, words "Done.". Web: a *Mark done* button on the
   row. Terminal: Alt+d in a transcript and in the Inbox dialog. The agent collects that Result like any other (R5).
5. **The conversation** (R6): an open to-do is an open exchange waiting on the person, so every surface shows the
   conversation waiting on the person, and the person is asked in any poll, which keeps it from closing by consensus.
   Marking done the last thing the person owes or is owed in a conversation is their yes to a poll there waiting on them (R6a): in the
   Result's own transaction, through `ConversationRepository.RecordVoteAsync` and `TryConcludeAsync`, as a vote would be.
6. **Instructions** (R7): ParleyInstructions, the tool description, the plugin's peers block and operator skill.
7. **Protocol 0.23, version 0.67.0** (R8).

## Technical Context

**Language/Version**: C# 14 on .NET 10; Razor Pages; Terminal.Gui v2; protobuf over gRPC
**Primary Dependencies**: existing only.
**Storage**: SQLite, unchanged schema 11; `exchanges.request_group` carries the to-do mark.
**Testing**: xUnit v3 on MTP. Broker.Tests (transaction, limits, duplicates, refusals), Server.Tests (wire), Mcp.Tests
(tool), Client.Tests (derivations), Web.Tests (Inbox page), Terminal.Tests (drawn screen, key tables), Spec.Tests.
**Target Platform**: Windows, Linux, macOS.
**Project Type**: distributed tool: broker, node, adapter, web console, terminal.
**Constraints**: payloads inert; agent and operator surfaces apart; every key declared in a table; no migration.
**Scale/Scope**: a few to-dos a Result; at most 10.

## Constitution Check

| Principle or boundary | How this feature stands |
|---|---|
| I. The specification is the product | SPEC.md §5.0, §5.3, §9.2 (`request_group`), §10.1 (`result`), §17 question 18 and §18 change with the code. |
| II. No agent has authority over another | Held. A to-do goes only to the person; it is a Request from the agent, which it may already send. |
| III. Identity is fixed by the launch | Held. The to-do's requester is the Result's sender, which the server takes from the caller. |
| IV. Terseness is a security control | Held. Each to-do is a Request held by the message cap; 10 lines of 300 characters a Result. |
| V. Invariants live in storage | Partly. The group's shape is the schema's check, distinctness is its index, the message cap its check. The count and length of to-dos are the broker's, recorded as a reduction: a rule needing a table rebuild is not worth a migration that feature 027 has reserved. |
| Agent and operator surfaces apart | No new operation. Mark done is the person's seat sending a Result, an agent operation the seat already uses. `SurfaceBoundaryTests` and `DriftTests` hold unchanged. |
| Payloads are inert | Held: the mark is the group, written by the broker. |
| Every message box behaves the same | Mark done sends fixed words and has no box; the row keeps its message boxes (`OneMessageViewAndOneComposerTests`). |
| Terminal keys | Alt+d declared in the Transcript and Inbox dialog tables, with a live condition. |

No unjustified violations.

## Project Structure

```text
specs/045-result-todos/
├── spec.md
├── plan.md
├── research.md
├── data-model.md
├── quickstart.md
├── contracts/wire.md
└── tasks.md
```

Source touched: `proto/parley.proto`; `Parley.Core` (`ResultTodos`, `ProtocolVersion`); `Parley.Store`
(`ExchangeRepository.GetRoleProgressAsync`); `Parley.Broker` (`Broker.ResultAsync`, `SayOutcome`); `Parley.Server`
(`AgentsService.Result`); `Parley.Mcp` (`parley_result`, `ParleyInstructions`); `Parley.Client` (`WaitingOnYou`,
`WaitingOnThePerson`, `Delivered`, `Inbox`, `Reading`, `SeatVoice.MarkDoneAsync`); `Parley.Web` (Inbox page, CSS);
`Parley.Terminal` (`ShellCommands`, `Shell`, `InboxWindow`); `plugins/parley`; `SPEC.md`, `README.md`, `docs/`.
