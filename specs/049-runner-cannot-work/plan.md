# Implementation Plan: When Claude cannot work, say so and get the work going again

**Branch**: `049-runner-cannot-work` | **Date**: 2026-12-13 | **Spec**: [spec.md](spec.md)

## Summary

The node reads why a turn failed from the runner's own error and reports it to every project that starts the agent. The broker holds it in
memory beside the turn and puts it on the operator's registry row. The node tries again by itself and, once the runner
works, restarts every agent it holds for that reason. Both screens draw a banner, the reason and Start everything.

## Technical Context

**Language/Version**: C# on .NET 10
**Dependencies**: none new
**Storage**: none; the schema stays 13
**Testing**: xUnit v3 (`Parley.Headless.Tests`, `Parley.Server.Tests`, `Parley.Cli.Tests`, `Parley.Web.Tests`, `Parley.Terminal.Tests`)
**Constraints**: a reason is never read from reply text; at most one try a minute a machine; nothing reaches an agent
**Versions**: protocol 0.27 (a new report and a new registry field); tool version bumped in the same change

## Constitution Check

- **I. The specification is the product.** SPEC.md §11.6, §18 and the protocol number change with the code. Pass.
- **II. No authority between agents.** A node restarts processes it holds, as it does for a person. Pass.
- **IV. Terseness.** The one new text is bounded at 200 characters, twice, and never reaches an agent. Pass.
- **Credentials are references, never values.** Parley reads no sign-in. Pass.
- **Nothing times out.** A held agent waits without limit; trying again never gives up. Pass.
- **UI work starts with mockups the owner approves.** Asked on exchange #193 on 2026-12-13; the owner approved them
  there as drawn, and phases 3 and 4 were built after that yes.

## Phases

1. **Know and say it** (no screen): the reader, the report, the broker, the registry, SPEC.md.
2. **Work starts again** (no screen): the node's tries and restarts.
3. **The web console**: the banner, the reason as a held-up state, Sign in again, Start everything. Needs the approval.
4. **The terminal**: the same. Needs the approval.
5. **Docs, version, gate.**

## Source

```text
src/Parley.Core/RunnerProblem.cs            the kinds, the record, its bound
src/Parley.Core/TurnStanding.cs             the problem beside the turn
src/Parley.Headless/ResidentAgent.cs        the runner's error, and its first answer, read off the stream (RunnerStanding)
src/Parley.Cli/TurnReporter.cs              sent to each project
src/Parley.Cli/RunnerWaits.cs               phase 2: when to try again, and which
src/Parley.Cli/NodeCommand.cs               phase 2: the restart itself, giving way to a person's
proto/parley.proto, src/Parley.Server/      the report, held in memory, on the registry row
src/Parley.Client/BrokerClient.cs           read back for both screens
```
