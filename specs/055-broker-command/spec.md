# Feature 055: start, stop and restart the broker, safely

**Asked for:** all-agents exchange #56: "We need an adapter for the broker, something like \"parley-broker.ps1 -restart -safe\"
which also has the start and stop capabilities". It follows #55, which described a safe restart as freeze, wait, restart, report.

## What the person gets

1. `parley broker start`, `stop [--safe]` and `restart [--safe]`, typed from any folder.
2. `parley-broker.ps1 -Start | -Stop [-Safe] | -Restart [-Safe]` at the repository's root, and `parley-broker.sh` beside it.
3. With safe, no agent is cut off in the middle of a turn, and every agent carries on after the restart.

## Requirements

- **FR-001** It acts only on the entry `parley autostart install` registered, through this platform's supervisor. A broker
  answering that the entry did not start is named and left alone. With no entry, it says how to get one.
- **FR-002** Safe freezes every agent in every project the entry serves, with an ordinary freeze, then waits until, for ten looks
  in a row, no frozen agent is held by a node and no agent the broker's process runs is in a turn, since one being started reads
  as at rest until it is up. There is no time limit. It says whom it waits for, once per change.
- **FR-003** An agent open outside Parley, or left running by a node that is gone, is named and not waited for: it does not end
  with the broker.
- **FR-003a** Who the process runs, and whether each is in a turn, is what the broker says (`implements`, SPEC.md §14), never worked
  out from a registry. So an agent retired, purged or withdrawn while it works, and one working here for a project another broker
  serves (SPEC.md §4.1.2), is waited for too. None of these is frozen.
- **FR-004** Giving up (Ctrl+C), no project found, a project that does not answer, an agent that cannot be frozen and a broker that does not stop
  each leave the agents this froze unfrozen wherever a broker answers, and name the rest. During the wait a project has a
  short while to answer again, and one missing from a look is never read as having no agents. An agent the person had frozen
  in a project stays frozen there.
- **FR-005** Stopping is done when the supervisor says so. A project that goes on answering is another broker's: it is named,
  left running, and what this froze there is unfrozen. Starting is done when every project answers;
  one that does not is named, with the log.
- **FR-006** An agent a node started is refused `stop` and `restart`, safe or not.
- **FR-007** Exit codes: 0 done or already so, 64 not understood, 69 could not, 130 given up.
- **FR-008** The scripts only pass their choice on. They hold no logic of their own.

## Not included

- A button in the terminal or the web console. The console ends with the broker, so it could not report the result.
- The `parley-node` entry of a machine with no broker of its own.
