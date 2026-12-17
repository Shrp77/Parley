# Plan: feature 055

- `ScheduledTasks.Stop` and `Running` (Parley.Setup): the scheduler's own API, as the calls beside them.
- `IBrokerEntry` and `InstalledBrokerEntry` (Parley.Cli): start, stop and running, for the scheduled task, the systemd user
  unit and the launch agent. A seam, so no test reaches the real entry.
- `BrokerCommand` (Parley.Cli): the order of acts, the wait and the undo. Freezing goes through `AgentFreezing`, as the
  terminal and the web console do.
- `Program.cs`: the verb, `--safe` as the command's own option, and Ctrl+C as giving up.
- The projects and the root are read from the installed entry, not from the shell.

**Why a command and not a script alone:** freezing and knowing who is in a turn are the broker's operations, over gRPC.

**Constitution:** nothing times out (the wait has no limit); no agent has authority (FR-006); no new broker operation and no
schema change. On the wire, `implements` names the agents the broker runs, and a stop says whether it is for a freeze. Version 0.70.19.
