# Implementation Plan: A repository that moved

**Branch**: `067-moved-folder` | **Date**: 2026-12-20 | **Spec**: [spec.md](spec.md)

## Summary

The node looks for every folder it starts an agent in, not only when work comes. A missing one holds the agent, as any
wrong setup does, and the broker stores when it was first missing. Nothing is retired for it. A move is a freeze with a
purpose: it is stored beside the freeze, says when the folder is free, and ends itself when the node reads the agent as
set up in another folder.

## Technical Context

**Language/Version**: C# on .NET 10. **Dependencies**: none new.
**Storage**: migration 014 adds columns to `agents`; schema 14. Rows are kept.
**Versions**: 0.73.0, protocol 0.29. `ReportWorkspaceGone` goes; a setup report carries the folder; two operator calls come.

## Constitution Check

- **The specification is the product.** SPEC.md §14 is reversed where it retires an agent for a missing folder, as the
  owner decided in exchange #295. §9.2, §10.2, §11.6 and the status table change with it. Pass.
- **Nothing times out.** A missing folder and a move both stand until something changes them. Pass.
- **No authority between agents.** A move is an operator call, refused to an agent as a freeze is. Pass.
- **Project membership belongs to the machine.** Parley moves, copies, enrols and writes nothing in a repository. Pass.
- **A store has one broker.** Each broker keeps its own agents' state; the surface loops over projects, as for a freeze. Pass.
- **UI work starts with mockups the owner approves.** Approved as drawn, 2026-12-20 (exchange #303). Pass.

## Decisions

- **In the store, not in a file of the machine's.** A screen reaches brokers only, and the agent may be on another machine.
  It is also where the freeze is, so a purge and a rename take it along with no new rule.
- **The first time it was missing is stored.** A setup reason is otherwise held in memory with the node that said it, so its
  time would start again at each logon, which is exactly the case the person described.
- **Missing and can't be opened are told apart.** Only a folder that is not there is said to have moved.
- **The look is cheap.** Whether the folder is there, each 30 seconds, for every agent this node starts. The full reading of
  the setup stays where it is, before a start. A folder must be missing at two looks before anything is said.
- **The look never keeps the folder from being moved.** It holds nothing open between looks.
- **A move outlasts a start of the broker.** Its freeze is a kept one. A freeze the person had made before is not the move's,
  and does not lapse while the move stands.
- **Each broker ends its own part.** The node tells every project what it read and in which folder. Set up, in another folder
  than the move left: the move ends there and the agent is asked to start if work waits. No surface has to be open.
- **An `unfreeze` at the broker cancels a move.** No surface sends one: each refuses to unfreeze an agent being moved, one or all
  at once, and points to the move's own cancel.
- **Safe means three things in every project at once**: the node is joined and says no process of the agent is left, no
  session is attached, and the freeze is in force. One project that can't be read keeps it from being said.
- **A move needs the agent's machine to be connected.** Otherwise nothing can say that the process has gone, so it is not
  offered; the Move page, opened all the same, says why.

## Phases

1. **Hold, never retire.** The look, the stored time, the removed report and its disk rules. No new screen.
2. **The move, behind the wire.** Store, broker, node, client. No screen.
3. **The words, once**, in `Parley.Client/Views`.
4. **The web console**, as approved.
5. **The terminal and `parley agents`**, as approved.
6. **SPEC, guide, skill text, version, gate.** Then the website's agent is told.

## Source

```text
src/Parley.Store/Migrations/014_moved_folder.sql   folder_missing_utc, folder_missing_path, moving_utc, moving_from, moving_froze
src/Parley.Store/AgentRepository.cs                reads and writes them; the lapse leaves a move alone
proto/parley.proto                                 SetupStanding.folder, StartMove, CancelMove, RegistryRow fields
src/Parley.Cli/SetupWatch.cs                       the look at every folder
src/Parley.Cli/NodeCommand.cs                      the retirement and its disk rules go
src/Parley.Server/BrokerRuntime.cs                 first missing, the end of a move, safe or not
src/Parley.Client/AgentMoving.cs                   one move over every project, like AgentFreezing
src/Parley.Client/Views/SetupHolds.cs, Moves.cs    the words and the steps
src/Parley.Web, src/Parley.Terminal                the screens
```
