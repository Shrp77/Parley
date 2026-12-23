# Implementation Plan: Say why an agent that is not set up is doing nothing

**Branch**: `065-says-why-not-set-up` | **Date**: 2026-12-18 | **Spec**: [spec.md](spec.md)

## Summary

`parley repair <agent>` puts a refused setup right by name and starts the agent. Then the node reads each checkout it
starts by the adapter's own rule, reports what is wrong, spends no turn on it, and starts the agent once it is right.
The screens give the reason and the repair command.

## Technical Context

**Language/Version**: C# on .NET 10. **Dependencies**: none new. **Storage**: none; the schema stays 13.
**Versions**: phase 1 changes no protocol (0.71.1). Phase 2 adds a report and a registry field, so the protocol moves.

## Constitution Check

- **The specification is the product.** SPEC.md §4.1.2 says what a repair does. §11.6 changes with phase 2. Pass.
- **No authority between agents.** An agent Parley started is refused the command. Pass.
- **Project membership belongs to the machine.** A repair never writes the registry, and writes no project to a
  repository. Pass.
- **UI work starts with mockups the owner approves.** Approved as drawn, 2026-12-18. Pass.

## Phases

1. **The command.** Built in 0.71.1.
2. **The node knows and says it** (no screen).
3. **The web console.** Mockups approved as drawn (the owner, 2026-12-18).
4. **The terminal and `parley agents`.** Mockups approved as drawn (the owner, 2026-12-18).
5. **Docs, version, gate.**

## Decisions

- **The file is repaired from the registry, never the registry from the file.** The move (`parley enroll --move`) carries
  an old file's projects into the registry because nothing else holds them. Here it would put an agent back in a project
  the person had taken it out of.
- **A numbered list, not the tick-box picker.** The picker is for many repositories at once, and its keys cannot be
  tested without a terminal.
- **The start waits 15 seconds.** A running session with no name reads its setup again every 10 seconds
  (`AdapterLinks.LookEvery`). A turn given before that is refused as the last one was.
- **An unattached agent is not "running" to a broker**, so `RunnerHolds.HeldBy` says nothing about it. Phase 2 needs a
  rule of its own.

## Source

```text
src/Parley.Setup/Move.Repair.cs       what a file needs, and writing it
src/Parley.Setup/RepairCommand.cs     the names, the list, the words
src/Parley.Cli/Program.cs             the verb, and the start after it
src/Parley.Mcp/ServerOptions.cs       the refusal names the repair
```
