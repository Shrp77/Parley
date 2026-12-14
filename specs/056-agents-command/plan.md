# Plan: feature 056

- `AgentsCommand` (Parley.Cli): reads every project's registry, groups rows by identity, resolves names, then acts once per agent.
  Standing comes from `Standing.Join`, freezing from `AgentFreezing`, the rest from `BrokerClient`.
- `BrokerCommand`: `status` and `log`, beside the acts of feature 055.
- `Program.cs`: the verb; `--all` is already taken centrally, and `--project` and `--broker` are refused because it reads every project.
- The scripts pass names on to `parley agents`, and with none named stay about the broker.
- The broker: `unfreeze` does nothing for a freeze it does not honour, so one that lapsed keeps the start it owes (SPEC.md §14).
- `AgentWithdrawal` (Parley.Setup): a retire or purge stops, changing nothing, when the registry cannot be read first.
- SPEC.md §10.2: the command line carries the five acts on an agent that can be undone.

**Constitution:** no agent has authority (FR-007); no new broker operation and no schema change; two additive wire fields, named in FR-006b. Version 0.70.22.
