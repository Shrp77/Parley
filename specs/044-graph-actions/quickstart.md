# Quickstart: Graph actions and stalled work

Run against a test console only: `parley-screens` builds a broker and console of its own (see `tools/Parley.Screens`).

1. Round `044-graph-actions`: one agent at work with held, queued and background work; one agent not running that owes two
   exchanges; one frozen agent that owes one.
2. Open the graph. The two stalled agents are drawn first, in the error colours, saying "OWES 2 · NOT BEING WORKED ON" and
   "OWES 1 · NOT BEING WORKED ON", their exchanges under them.
3. Click the working agent. A menu opens beside it: Open its page, Send it a Request, Stop after its turn, Restart after
   its turn, Freeze in its project, What it is responsible for, Its conversations. Escape closes it and the focus is back
   on the agent.
4. Tab to a queued exchange and press Enter: Open at this exchange, Move to another conversation, Spin off a new
   conversation. Arrow Down moves through them.
5. At phone width, tap the frozen agent: a bottom sheet opens with Unfreeze and no Stop.
6. Wait fifteen seconds with a menu open: it stays open.
7. Open the agent that is not running: its menu offers Start it, which opens the Start page and asks. The frozen one and the
   working one offer no Start it.
8. Open All Agents and choose Held-up work: both stalled agents, each exchange with its project, conversation, number, who
   asked, the ask and how long it has waited; Open at this exchange, Move to another conversation and Close its
   conversation on each; Start it on the one not running and Unfreeze on the frozen one. Nothing acts until its page is
   confirmed.
9. Pin the graph at 1440 wide on Conversations: every name is whole.
