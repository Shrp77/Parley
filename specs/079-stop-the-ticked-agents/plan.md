# Plan 079: Start, Stop and Restart for the ticked agents

Spec: [spec.md](spec.md). Tasks: [tasks.md](tasks.md). Approved look (untracked, main checkout): `.scratch-412/412-1` to `412-5`, with
`developer-notes.md`. Built on feature 078 (0.84.0), after it is released.

## Decisions

**D1. The lasting stop is today's kept freeze, renamed.** `keep_frozen` already outlasts a start of the broker, is honoured at the one place a
start or a turn is asked for (`BrokerRuntime.Ask`), is carried by a rename, and pays what it put off when lifted. No second mechanism is added.
What goes is the freeze that lapses by itself, as a person's choice.

**D2. One column says why an agent is held.** `frozen_utc`, `frozen_run` and `keep_frozen` mean four things by combination: a person's freeze, one that lapses,
a move's, and a start still owed. Migration 019 replaces them with `held_utc` and `held_for`, one of `person`, `restart` (the safe restart's), `move`
and `owed` (lifted, its start not yet asked for), and `held_run` for `restart` alone. A person's freeze of either kind becomes `person`. A move's own
stays `move`, which is what `moving_froze` said, so that column goes. A move of an agent the person had stopped leaves it `person`, and a stop made during a
move makes it `person`: neither ends with the move. A stop is recorded for any registered agent, though no node is here or it is open outside Parley.

**D3. The wire.** `Stop` takes `now` and records the stop. `Start` clears it, or a safe restart's hold, and starts. `CarryOn` takes back a stop that is still
waiting for a turn. `Freeze` and `Unfreeze` become `Hold` and `Release`, for the safe restart only. `WAKE_OUTCOME_FROZEN` becomes `WAKE_OUTCOME_STOPPED`. The
A sender whose receiver is held by the safe restart alone is told `WAKE_OUTCOME_RESTARTING`. The
protocol's minor goes up. `Start` has `end_stop_only` too: a surface ends the stop in each project and starts the agent in the last one, or each project would
buy it a turn. `Start` is refused while a move stands, and `Restart` of a stopped agent is refused with *start it instead*.

**D4. Taking a stop back reaches the node.** An ending that waits for a turn is dropped if the turn still runs, and the node says which happened. The two are
decided under one lock. One that would not wait, and a restart, are not taken back.

**D5. Cutting one agent off.** With `now` the node ends the one process with the ten seconds `StopEveryoneAsync` gives each, for a stop and for a restart.
Without it both wait for the turn however long it runs. A later ending that would wait does not undo a `now`. The broker's own ending is untouched.

**D6. The node keeps the stop for every project.** Each broker tells the node who is stopped when it joins and at each change. The node's shared table keeps the union by
agent identity, and declines a start or a turn from any project while one says stopped. What a broker said stays in force while that broker is away, for the
node's own life: a stop is lifted by a word, never by silence. At the node's start only the brokers that answer are known, which SPEC.md says. The word of a
project the agent was taken out of on this machine does not count, since nothing there could lift it. The last start or turn declined is kept, and asked again about two
seconds after no project says stopped, unless the person's own start came first or they stopped it again.

**D7. One rule for who is acted on**, in `Parley.Client/Views`: for a set of agents and an act, who is reached, who is left alone and the
sentence for each. The wording sits beside it, and the words for a process left running stay in `StoppingWords`.
A surface draws the question from what it read; `AgentActing` reads every project again when the act arrives, decides again by the same rule, acts in each project
that lists the agent, and says by name what was done, what was not, and which project could not be asked. An agent whose computer is not connected is left alone, as the
boards have it, though a broker would record the stop. *Start* reaches an agent that was stopped and is open in an editor, since nothing else ends that stop: it is not
started. The registry row gains `messages_waiting`, the messages an agent has not collected, for the notices and the question.

**D8. Stopping several is asked at once**, not one after another, with each project's answer gathered by agent (as `RestartHold` does for a safe restart).

## What must keep working

The safe restart, a move, *Start anyway*, a start taken back for an outside session, an agent left running by a node that is gone, and the reason a runner cannot take turns.
Each has tests today that name the freeze: they are changed to the new words and must otherwise pass unchanged, except where this spec changes the rule.
