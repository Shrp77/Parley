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

- `TurnEnded.runner_problem = 9`: absent for a turn that ended any other way. Ignored on a clean turn. An unspecified kind
  is no problem.
- `RegistryRow.runner_problem = 24`: operator-only. `ListAgentsReply` carries none of it (FR-014).
