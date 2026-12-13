# Data model: 049

Nothing is stored. No migration; the schema stays 13.

## RunnerProblem (Parley.Core)

| Field | Rule |
|---|---|
| `Kind` | `SignedOut`, `OutOfCredit` or `UsageLimit` |
| `Message` | the runner's words, neutralised, one line, at most 200 characters; may be empty |
| `Resets` | when a usage limit resets, or null; dropped for another kind, or more than 31 days from the reader's clock |

## Held by the broker, per agent, in memory (FR-003)

`HeldProblem(Machine, Turn, Problem?, Since)`. `Turn` is the start of the turn that said it.

- A turn that ends with a problem sets it. `Since` is kept while the kind stays the same.
- A clean turn holds "none" at that turn's start.
- A report about an older turn than the one held changes nothing, so a slow report cannot bring a problem back.
- Any other ending (timed out, process died, an error the node does not know) leaves what is held.
- The node leaving removes it. A broker's restart forgets it.
- It is read only while the agent's turns are reported (`TurnsReported`), so one open outside Parley shows none.

## Held by the node, per machine (FR-007, FR-008)

Per kind: the checkouts held and who to restart each for; when the last try began; the next wait, 1 minute growing to 5.
