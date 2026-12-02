# Contract: the graph's node menus

Every entry is a link to an existing page (GET), or the existing GET form naming a new conversation. P is the project, A
the agent's name in P, C the conversation, X the exchange, M the Request's message id.

## Parley (the root)

| Entry | Goes to |
|---|---|
| Inbox | `/Inbox` |
| Health of P (one per project served; just "Health" when the console serves one project) | `/Projects/Health?project=P` |

## An agent

In the order they are drawn:

| Entry | Goes to | When |
|---|---|---|
| Open its page | `/Projects/Agent?project=P&agent=A` | always |
| Send it a Request (form: Call the conversation) | `GET /Conversations/Detail?project=P&id=<name>&With=A` | always |
| Start it | `/Projects/Act?project=P&action=start&subject=A` | `AgentOffers.Start` names P (R8) |
| Stop after its turn | `/Projects/Act?project=P&action=stop&subject=A` | `AgentOffers.Stop` names P |
| Restart after its turn | `/Projects/Act?project=P&action=restart&subject=A` | `AgentOffers.Restart` names P |
| `<project> could not be read, so a freeze there is not known. See its page`; `A project, or more than one, could not be listed, so a freeze there is not known. See its page`; or both together, `<project> could not be read and a project, or more than one, could not be listed, so a freeze there is not known. See its page` | `/Projects/Agent?project=P&agent=A` | Start or Restart was withheld because a registry could not be read or a project could not be listed |
| Freeze / Unfreeze (in P, one per project served) | `/Projects/Act?project=P&action=freeze|unfreeze&subject=A` | always; Unfreeze where P's row is frozen |
| What it is responsible for | `/Projects/Ownership?project=P#agent-A` | always |
| Its conversations | `/Projects/Agents?project=P&participant=A` | always |

Every act is decided once for the agent across every project that serves it, whatever the filter chose
(`WorkingAgent.Offers`, data-model.md); only Freeze and Unfreeze read one project's row, as a freeze is kept per project.
Start, Stop and Restart act in the project the decision names. While any project's registry could not be read, or a
project could not be listed, neither Start nor Restart is offered. An agent that would otherwise have been offered one
gets one line instead, `<project> could not be read, so a freeze there is not known. See its page` (or `A project, or more
than one, could not be listed, so a freeze there is not known. See its page`, or both joined by "and"), linking to the agent's page; the Held-up card, which offers no Restart, says the same only where Start was withheld. A bounded or failed read of work
withholds nothing. The links act in the agent's home
(`AgentOffers.Home`): a project the filter left, chosen in this order: working there, then the best presence rank, then
where it owes the most, then by name. Where the agent serves several projects, each of these entries ends `in P`.

## A held or queued exchange

| Entry | Goes to |
|---|---|
| Open at this exchange | `/Conversations/Detail?project=P&id=C#mM` (no anchor when M is unknown) |
| Move to another conversation | `/Conversations/Move?project=P&id=C&x=X` |
| Spin off a new conversation | `/Conversations/SpinOff?project=P&id=C&from=M` (no `from` when M is unknown) |

## Held-up work (All Agents, `/?tab=agents&by=held`)

The agents `WorkNow.Stalled` returns, each a card; under each, every exchange it owes that was read.

| On | Entry | Goes to | When |
|---|---|---|---|
| the agent | its name | `/Projects/Agent?project=P&agent=A` | always |
| the agent | Start it | as on the menu | as on the menu |
| the agent | Unfreeze in P | `/Projects/Act?project=P&action=unfreeze&subject=A` | P's row is frozen |
| the agent | the line saying which project could not be read (or that a project could not be listed), so a freeze there is not known; "See its page" | `/Projects/Agent?project=P&agent=A` | Start was withheld because a registry could not be read or a project could not be listed (FR-025) |
| the agent | Its conversations, after "N more exchanges it owes are not listed here." | `/Projects/Agents?project=P&participant=A` | it owes more than its card lists |
| an exchange | Open at this exchange | as on the menu | always |
| an exchange | Move to another conversation | as on the menu | always |
| an exchange | Close without answering | a button that submits the page's copy of the Inbox's Close form, `POST /Inbox?view=closed&handler=Close` with `For=P` and `Exchange=X` | the person sent its Request (the owner, exchange #71) |
| an exchange | Close its conversation | `/Projects/Act?project=P&action=forceconclude&subject=C` | always |

The fragment is `/?handler=HeldUp`, with the page's `scope` and `q`, and `calm=true` when the person's switch is on; it holds
links and that one button, never a form. With `calm=true` the calm stalls follow the alarmed ones under "Waiting, not
stalled", with the same entries.

## By state's link (All Agents, `/?tab=agents`)

| Entry | Goes to | When |
|---|---|---|
| N held up | `/?tab=agents&by=held`, with the page's `project`, `scope` and `q` | N, the agents Held-up work lists with its switch off, is more than zero |

The fragment is `/?handler=HeldCount`; it is empty when N is zero.

## A background task

| Entry | Goes to | When |
|---|---|---|
| Open *where it goes* (the link drawn as `TaskWords.Link` says it) | the task's link, through `TaskLinks.Href` | the agent gave one |
| Open the agent | the agent's page in the project that named its tasks | always |

## Markup

- Node: `<g class="pg-hit" role="button" tabindex="0" aria-haspopup="dialog" aria-expanded="false" aria-controls="pg-m-N"
  aria-label="..." data-pg-node="KEY">`.
- Node key (`data-pg-node`): `root`; `a:K` for an agent and `t:K:i` for its task `i`, where `K` is `WorkingAgent.Key`
  (`identity@machine`, or the agent's name where it presented no identity), which the filter cannot change; `x:P:X` for
  an exchange. The fold button's `data-pg-fold` is `K` too.
- Menu: `<div class="pg-menu" id="pg-m-N" role="dialog" aria-labelledby="pg-m-N-h" tabindex="-1" data-pg-menu hidden>`
  in `.pg-menus` inside the stage, with `<h3 id="pg-m-N-h">`, a Close button (`data-pg-close`) and a `<ul>` of links.
  As a bottom sheet it carries `aria-modal="true"` and a scrim (`data-pg-scrim`) behind it.
