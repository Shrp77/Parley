# Data model: Graph actions and stalled work

Nothing is stored. These are the in-memory shapes the graph is drawn from.

## WorkInput (changed)

| Field | Meaning |
|---|---|
| `Waiting` | The project's wait-for graph, or null when it could not be read (or its registry could not). New. Counts what each agent owes and whom it waits on. |

## OwedWork, WorkItem (changed)

| Field | Meaning |
|---|---|
| `Request` | The message id of the exchange's Request, or null when it was not read. New. The menu's Open anchors on it and Spin off starts from it. |
| `From` | Who sent the Request, or null when it was not read. New. Held-up work says who asked, so the person can judge whether it still matters. |
| `AskedBy` | Whose word waits for the agent's answer: `From`, except where the agent sent the Request itself and the other side asked a question back, when it is that other side. New; carried on `WorkItem`, whose `QuestionBack` says which case it is. |

## AgentStall (new)

| Field | Meaning |
|---|---|
| `Owes` | How many open exchanges wait on the agent, across the projects drawn. |
| `Reason` | The reason's words (research R2). |
| `Mark` | The console's mark for it. |
| `Alarm` | Whether nothing will move the work on its own: drawn in the error colours and first. |
| `Partial` | Whether fewer of what it owes were read than it owes (a bounded or failed read). Its words then say it owes N, not all read, and its box's tag OWES N+, whatever the reason. |

## WorkingAgent (changed)

| Field | Meaning |
|---|---|
| `Stalled` | What holds it, or null for an agent at work. Stalled means `Alarm` is true; a calm one (waiting on somebody else, or one Parley cannot see into) is drawn waiting, not stalled, and is offered no Start. |
| `PartlyRead` | Whether fewer of what it owes were read than it owes, in any project (the same helper as the stall's `Partial`). Nothing drawn for it may say it holds nothing; under what was read the picture draws a `NotRead` box, "and more not read". |

`WorkBoxKind.NotRead` (new): the box under what was read of a partly read agent's work, saying more was not read.

## AgentPost (changed)

One project's row of the agent: `Project`, `Name` and `Frozen`, and nothing else. A freeze is the one fact kept per
project, so Freeze and Unfreeze are the only acts read from a row. No act is decided from one row (lens 1, round 3).

## AgentOffers (new)

What the agent may be offered, decided once across every project's row, whatever the filter chose. `WorkingAgent.Offers`
holds it; the graph's menu, its list and Held-up work read every act from it. `Home`, `Start`, `Stop` and `Restart` are
each an `ActIn`: a project and the agent's name there, and no row's freeze, so nothing can decide from one row through
the decision.

| Field | Meaning |
|---|---|
| `Home` | Where its page, the Request form, what it is responsible for and its conversations open: a project the filter left, chosen in this order: working there, then the best presence rank, then where it owes the most, then by name. Each link names it when the agent serves several projects. |
| `Start` | Where Start it is offered, or null. Only a stalled agent, with no process running in any project, no row frozen, open outside Parley or left running by a node that is gone, every project's registry read and every project listed. The project is the first whose row can ask a start: the home, then the projects chosen, then the rest. |
| `Stop` | Where Stop after its turn is offered, or null. Its process runs, Parley started it and a node holds it (no row open outside Parley or left running), in the first project whose own row is not frozen, in the same order. Kept while a registry could not be read. |
| `Restart` | Where Stop is, and null when any row is frozen, any project's registry could not be read, or a project could not be listed. |
| `Frozen` | Whether any row is frozen. |
| `Projects` | How many projects serve it. |
| `Unread` | Every project the console serves whose registry could not be read. A freeze is kept in the registry, so while there is one, no agent is offered Start or Restart. A bounded or failed read of work is a note, not an unread registry. |
| `Unlisted` | Whether the console's list of projects left a project out because it could not be read: a freeze in it is not known either. Taken from the same look that chose which projects to read (`BrokerDirectory.Read`, returned by `WorkReading.ReadAsync`), never from a second look, which could find the project repaired after it went unread. |
| `StartWithheld` | Whether Start in particular was withheld. Held-up work offers no Restart, so its card says why only then. |
| `Withheld` | Whether Start or Restart would have been offered but for `Unread` or `Unlisted`. Only then does `Unknown` say why in one neutralised line (`warehouse could not be read, so a freeze there is not known`, `A project, or more than one, could not be listed, so a freeze there is not known`, or both: `warehouse could not be read and a project, or more than one, could not be listed, so a freeze there is not known`), drawn with a link to the agent's page. |

`WorkingAgent.Key` is `identity@machine`, or the name where no identity was presented: the one key rows are grouped by.
The agent's fold and its boxes are found by it, so neither changes with the filter.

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
