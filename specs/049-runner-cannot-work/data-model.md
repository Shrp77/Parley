# Data model: 049

Nothing is stored. No migration; the schema stays 13.

## RunnerProblem (Parley.Core)

| Field | Rule |
|---|---|
| `Kind` | `SignedOut`, `OutOfCredit` or `UsageLimit` |
| `Message` | the runner's words, neutralised, one line, at most 200 characters; may be empty |
| `Resets` | when a usage limit resets, or null; dropped for another kind, or more than 31 days from the reader's clock |

## Held by the broker, per agent, in memory (FR-003)

`HeldProblem(Machine, Sequence, Problem?)`. `Sequence` is the node's reading number, as background work's is.

- A report with a problem sets it. `Since` is kept while the kind stays the same.
- A report that the runner answered holds "none" at that number.
- A report older than the one held changes nothing, so a slow report cannot bring a problem back over a newer reading.
- Nothing is reported for any other ending (timed out, process died, an error the node does not know).
- The node leaving removes it. A broker's restart forgets it. A person's stop or freeze removes it once the stopped
  process has gone (`ReleaseAsync`); a retirement or purge removes it at once (`ForgetProblem`); a restart keeps it until the new process says. A launch the node calls a start
  (`LaunchReport.fresh_start`) lets it go in every project, held as nothing known at the launch's number.
- A surface counts it only on an agent that is running and not frozen (`RunnerHolds.HeldBy`).
- It is read only while the agent's turns are reported (`TurnsReported`), so one open outside Parley shows none.

## Held by the node, per machine (FR-007, FR-008)

`RunnerWaits`, one for each table of processes. Per checkout: its process, the reason, whether it is being tried and when it
last was, when its own limit resets if its runner said, and whether this hold began with its runner coming and going. Per reason: the next wait (1 minute growing to 5) and when it is due, and when it last came and went (failed within ten minutes of its own answer). Per checkout that
answered: when it was last tried, when it answered and the wait its reason had reached then. When this machine last tried anything.
