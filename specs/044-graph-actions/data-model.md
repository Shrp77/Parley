# Data model: Graph actions and stalled work

Nothing is stored. These are the in-memory shapes the graph is drawn from.

## WorkInput (changed)

| Field | Meaning |
|---|---|
| `Waiting` | The project's wait-for graph, or empty when it could not be read. New. Counts what each agent owes and whom it waits on. |

## OwedWork, WorkItem (changed)

| Field | Meaning |
|---|---|
| `Request` | The message id of the exchange's Request, or null when it was not read. New. The menu's Open anchors on it and Spin off starts from it. |
| `From` | Who sent the Request, or null when it was not read. New. Held-up work says who asked, so the person can judge whether it still matters. |

## AgentStall (new)

| Field | Meaning |
|---|---|
| `Owes` | How many open exchanges wait on the agent, across the projects drawn. |
| `Reason` | The reason's words (research R2). |
| `Mark` | The console's mark for it. |
| `Alarm` | Whether nothing will move the work on its own: drawn in the error colours and first. |

## WorkingAgent (changed)

| Field | Meaning |
|---|---|
| `Stalled` | The stall, or null for an agent at work. |

## AgentPost (changed)

| Field | Meaning |
|---|---|
| `Stoppable` | Whether its page offers Stop and Restart in that project: running as a process Parley started, not frozen, not left running, not retired. |
| `Startable` | Whether a start can be asked in that project: presence startable, not frozen, not open outside Parley, not retired. Start it is offered on a stalled agent only. |

## Held-up work (web)

| Field | Meaning |
|---|---|
| `Agents` | The stalled agents the filters leave in, alarmed first, each with its exchanges oldest first; the calm ones only when `Calm` is on. |
| `Problems` | Each project that could not be read, or not in full. |
| `Now` | When it was read, for how long each exchange has waited. |
| `Calm` | Whether the person's switch is on (the owner, exchange #71). `Alarmed` and `Waiting` split `Agents` by the stall's alarm. |

## Held-up count (web)

| Field | Meaning |
|---|---|
| `Agents` | How many agents Held-up work lists with its switch off, under the same project and search. |
| `Href` | The Held-up work view, with the same `project`, `scope` and `q`. |

## Node menu entry (web)

| Field | Meaning |
|---|---|
| `Label` | What it says. |
| `Href` | Where it goes: an existing page, never a POST. |
| `External` | Whether it leaves the console (a task's web link), so it opens in a new tab with no referrer. |
