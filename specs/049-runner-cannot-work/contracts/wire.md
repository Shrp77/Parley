# Wire: protocol 0.27

```proto
message RunnerProblem {
  RunnerProblemKind kind = 1;
  string message = 2;       // the runner's own words, one line, at most 200 characters
  string resets_utc = 3;    // when a usage limit resets; empty when not known
  string since_utc = 4;     // when the broker first heard it; set only on a registry row
}
enum RunnerProblemKind { UNSPECIFIED; SIGNED_OUT; OUT_OF_CREDIT; USAGE_LIMIT }
```

- `TurnReport.runner = 6`, a `RunnerStanding { RunnerProblem runner_problem = 1; int64 sequence = 2; }`, sent to every
  project that starts the agent. No problem means the runner answered. A kind the broker does not know is ignored whole.
- `LaunchReport.fresh_start = 7`: true when the node starts an agent that was not running, told to every project it
  starts the agent in. The broker then holds "nothing known" at the launch's number, so a late report of the last process
  cannot bring its reason back. False for a restart, a person's or the node's own retry, and for a rejoin's announcement.
- `RegistryRow.runner_problem = 24`: operator-only. `ListAgentsReply` carries none of it (FR-014).
