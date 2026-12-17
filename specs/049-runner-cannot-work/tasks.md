# Tasks: 049

## Phase 1: know and say it (US1 and US3, no screen)

- [x] T001 `RunnerProblem` and its bound in `src/Parley.Core/RunnerProblem.cs`
- [x] T002 Read the runner's error, and a limit's reset time, in `ResidentAgent`; `RunnerStanding`, told through `OwnWork`
- [x] T003 [test] `RunnerProblemTests`: each kind; reply text never counts; a recovered error, a sub-agent's error and an unknown error are none
- [x] T004 Wire: `TurnReport.runner`, `RegistryRow.runner_problem`; protocol 0.27
- [x] T005 `TurnReporter` sends it; `NodesService` reads it; `BrokerRuntime` holds it as data-model.md says
- [x] T006 `TurnStanding.Problem` on the registry and in `BrokerClient`
- [x] T007 [test] `RunnerProblemReportingTests`: set, cleared by an answer, kept over a late report, gone with the node, never on an agent's roster
- [x] T008 SPEC.md §11.6 and §18; CLAUDE.md State

## Phase 2: work starts again (US2)

- [x] T009 The node's record of held checkouts by kind, shared by every project it serves
- [x] T010 Try one: at the reset time, else after 1 minute growing to 5; a try is today's Restart, first turn watched
- [x] T011 On success restart every other live checkout held for that kind
- [x] T012 [test] with a fake clock: the timing, one try at a time, a frozen agent left alone, a person's stop winning
- [x] T013 SPEC.md §11.1

- [x] T013b From the two security passes of 2026-12-13 on 3b742d64, none above low, all to fix with the next change to `src`:
  - a registry that cannot be read when a try is due counts as "try later", not as the copy taken when the agent was last
    asked (later replaced by `Revival.LastFor` reading each project afresh), so an agent the person withdrew is not
    restarted;
  - a runner that answers and then fails again keeps the longer wait, instead of one restart a minute;
  - one agent's answer does not restart another before that one's own reset time, and SPEC.md 11.1 says which rule wins;
  - a purge clears the agent's reason, so a new agent of that name does not show it;
  - a retry that cannot start the new process says so in the node's log.
  Settle first: an agent retired or purged from another machine is still tried, because only this machine's registry is asked;
  a person's Stop that lands between the two processes is answered "not running", and the retry starts the agent anyway.
  Settled since: such a Stop still reaches the node, which does it instead of the restart (SPEC.md §11.1 item 4).

## Phase 3: the web console (US1, US3, US4). The owner approved the mockups on exchange #193

- [x] T013a Settle first: an agent stopped or frozen while held keeps its reason on the broker until it next runs, so a
  banner would stay after the cause has gone
- [x] T014 A held reason in `WorkNow.Stalled`, ahead of the other held-up states
- [x] T015 One banner a machine and reason in `_Layout.cshtml`; the confirmation after
- [x] T016 Sign in again: the steps, the command with Copy, the runner's words
- [x] T017 Start everything that is held up on Held-up work. The held-up region is refreshed and holds no form, so the
  button opens a page (`/StartHeld`) that lists what it will start and starts it on one press
- [x] T018 Screens at three widths (round `tools/Parley.Screens/rounds/049-runner-cannot-work`) against the mockups. The icon subset could not gain new glyphs (the full font is not
  in the repository), so the banner and dialog use the glyphs the subset has: warning, info, check, close

## Phase 4: the terminal, on the same approval

- [x] T019 Banner, row words, Sign in again, Start everything, with declared keys

## Phase 5

- [ ] T020 README, docs, version, hygiene grep, smoke, the review gate
