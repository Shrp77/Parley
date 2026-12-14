# Feature 056: agents from the command line, and a look at the broker

**Asked for:** all-agents exchange #57: "The broker adapter should also have things like listing the agents and starting, stopping
or restarting a single agent or a list of agents, don't you think? What else should it be capable of?" The person agreed the
five items below, and what stays out.

## What the person gets

1. A list of every agent: what it is doing, how many exchanges wait on its next word, and its projects.
2. Start, stop and restart one agent, several or every one.
3. Freeze and unfreeze the same way.
4. `parley broker status`: whether it runs, its version, which projects answer, who is in a turn.
5. `parley broker log`: the end of its log.

Each is also a choice of `parley-broker.ps1` and `parley-broker.sh`.

## Requirements

- **FR-001** An agent is one row and one act, whatever each project calls it, matched by its identity and machine (SPEC.md §4.1.1).
- **FR-002** Every name is resolved before anything is asked. One that fits nobody, or more than one agent, does nothing to anyone.
- **FR-003** A stop and a restart wait for the turn, as they do on every surface. The command reports that the node was asked, and
  does not wait itself.
- **FR-004** Freezing goes through `AgentFreezing`, in every project that lists the agent, and is an ordinary freeze.
- **FR-005** What cannot be done is said per agent and does not stop the rest: retired, frozen, open outside Parley, no node.
- **FR-006** A project that cannot be read or does not answer is named, the rest is done, and the exit code is 69.
- **FR-006a** It acts on this machine's own projects. One an agent here is in by address is another broker's: the list, a freeze
  and `--all` name it. With `PARLEY_BROKER` set it refuses, so that an agent of the same name here is not acted on instead.
- **FR-006b** An act other than a freeze within fifteen seconds of a broker start waits until they are up, because an agent that outlived the last broker reads
  as not running until it connects again, and a start would put a second process beside it. It looks again once it has read, and
  before each agent: where the broker started again meanwhile, nothing more is asked. A start also names the run of the broker that
  was read (`RegistryReply.broker_run`), and another run, or one that has begun to stop, refuses it. These two fields are the only
  ones the feature adds to the wire.
- **FR-007** An agent a node started may list, and is refused every act.
- **FR-008** `parley broker status` exits 0 only when the entry runs and every project answers.
- **FR-009** Text from a broker or the log is drawn with its control characters neutralised.

## Not included

Retire, purge, prune, closing a conversation and killing an agent mid-turn: each loses something, so the person reads what first,
on a screen. The bare verbs (`parley stop`) stay refused, and a freeze that outlives a broker start stays on the screens.
