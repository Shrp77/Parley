# Runners

Read this before changing how a node starts or speaks to an agent process, `AgentRunner`, `InvocationCommand`, the
runner readers in `ResidentAgent`, `--command`, or a file enrolment writes for one runner only. How it works, for people:
`docs/runners.md`. The rule: SPEC.md §4.1.2 and §11.1.

- **One detection.** Which runner a command starts is `AgentRunner.DetectKind` (Parley.Configuration), from the
  executable's name, and nothing else decides it. Unknown is Claude Code, so every older command keeps working.
- **What changes together.** A runner is `RunnerKind` + `DetectKind` + `IsAgentProcessName`; its arguments in
  `InvocationCommand.Parse`; its turn line in `ResidentAgent.BuildTurnMessage`; its reader beside `ReadClaude`;
  the arguments it cannot take in `AgentRunner.CommandRefusal`; and,
  when it does not read `.mcp.json` or `CLAUDE.md`, `RunnerServers.FileOf`, `SetupHolds.RunnerFile`,
  `EnrollCommand.InstructionsFile`, `EnrollmentPlan.DescribeClientMcp`,
  `Enrolment`'s runner-file hold, and the instructions pick `Enrolment.AddAsync` makes under its holds for the terminal
  (`Adding.InstructionsOf`). A change to one without the others is a defect.
- **Read only fields that are known.** A reader maps a runner's lines onto `RunnerEvent` from the fields its vendor documents,
  or that a real run showed and `docs/runners.md` records.
  No Claude Code field name in another runner's reader: the first Antigravity reader did that and read nothing real.
- **`.mcp.json` is written for every runner** and is the only file holding the identifier. A runner's own server file
  (`.agents/mcp_config.json`) holds the plain `parley` entry and nothing about the machine, follows every `.mcp.json`
  writer rule in `broker.md`, and is refused, not skipped, through a link.
- **A runner's stderr is kept and logged only through `StderrTail`** (`Parley.Headless`), which judges each line before
  it is kept, because it may hold a credential. Guards: `StderrTailTests`, `TheLogSaysWhyAProcessEndedTests`.
- **A refused call is logged by its kind only** (`RefusedTools`), never by its command line or arguments. Guard:
  `TheLogSaysWhatATurnWasRefusedTests`.
- **Guards.** `tests/Parley.Headless.Tests/AntigravityRunnerTests.cs` (detection, arguments, reader, a fake resident
  session) and `tests/Parley.Cli.Tests/EnrollingAnAntigravityAgentTests.cs` (what enrolment writes, again, described,
  through a link), and the terminal's add in `AddingTests` (the pointer in the runner's file). A new runner gets the same
  set.
- **What an agent may use is the person's to say, for every runner.** Parley never writes in `~/.gemini`, and never
  adds a permission to a command: Antigravity's `--settings` replaces the person's own allow list. Enrolment only says which
  rule to add (`EnrollmentPlan.AllowInAntigravity`). A remedy on a surface that does not know the runner is worded for both.
- **The node reads one file there, `antigravity-cli/settings.json`, and starts no Antigravity agent while it cannot be read** (`RunnerSettings`,
  the owner, 2026-12-28): Antigravity drops the whole file then, the person's rules too, and says nothing. What counts as unreadable is what
  `agy` 1.6.4 was seen to drop, no more (strict JSON in UTF-8 with an object at the top; `permissions`, in small letters, an object, though `Deny` in it is `deny`; its lists hold texts only; the
  website's agent tried each), and beyond that only what Parley itself cannot read: a name that is no valid text, over 1 MiB, over 64
  deep. A file held for less stops work for nothing. A test gives `SetupWatch.Home` a folder of its own.
- **Antigravity's `result` totals are the session's.** `AntigravityTurns` turns them into each turn's own, one instance per
  process. A new number read from that line goes through it (`EachAntigravityTurnIsToldItsOwnTests`).
- **No test starts the real `agy`.** One that needs an Antigravity process gives the full path of a stand-in (`AgyStub`),
  never the bare name, which would be looked for on the `PATH`.
- **What was checked against the real `agy`, and what was not, is in `docs/runners.md`.** Do not state an unchecked point as
  fact, and update that list when one is settled.
