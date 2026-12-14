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
- **FR-002** Safe freezes every agent in every project the entry serves, with an ordinary freeze, then waits until no agent a
  node holds is attached or in a turn for ten looks in a row, since one being started reads as at rest until it is up. There is
  no time limit. A retired agent a node still holds is asked to stop and waited for too. It says whom it waits for, once per change.
- **FR-003** An agent open outside Parley, or left running by a node that is gone, is named and not waited for.
  So is one retired, purged or taken out of a project while it worked, since its node reports on it no more; the command says a turn of
  its may be cut off. Having the node go on reporting it is a follow-up.
- **FR-003a** An agent this machine's node runs for a project another broker serves (SPEC.md §4.1.2) ends with this broker too. It is
  asked to stop, which waits for its turn, and waited for until it has gone; it is asked again if it is still here a while later, and
  never frozen. A broker that goes on not answering, an agent that cannot be asked, one no node reports on for 45 looks and a
  project recorded at two addresses do not hold the stop: each is named as one where a turn may be cut off. One withdrawn from its
  only project there before the command ran is in no registry and cannot be named. An Agents registry that cannot be read ends the stop.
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
