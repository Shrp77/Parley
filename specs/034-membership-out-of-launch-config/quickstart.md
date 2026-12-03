# Quickstart: proving feature 034

Run with `PARLEY_CONFIG` set to a temp root and `PARLEY_BROKER` unset on a test rig, never against the live deployment. Steps marked **by hand** cannot run in CI. PR #103 never ran its by-hand steps, so this feature's merge decision must say which of these ran.

## 1. One entry, two projects

1. Name projects `acme` and `beta`. `parley enroll <folder> --name infra`, then `--into acme` and `--into beta`.
2. `git status` in the checkout: `.mcp.json` holds one entry and an identity. Search it for `acme` and `beta`: nothing.
3. Enrol again: no repository file changes.
4. **By hand**: open a real Claude Code session in the checkout. It prompts or not (record which). Exchange a Request and Result in each project from one session.
5. Create the same exchange number in both, then reply with no `project`: refused, names both, nothing sent.
6. Stop `beta`'s broker. Work in `acme` carries on. An act in `beta` says the broker cannot be reached.

## 2. A node-started agent has its tools

1. **By hand**: with `parley` not yet approved in that checkout, have the node start the agent with a Request. It must answer through Parley. This is `research.md` R1's unverified inference, and failure here stops the design until it is solved.
2. Repeat with `disabledMcpjsonServers` listing `parley`: `--move` refuses that repository, and enrolment says why.

## 3. Two machines

1. Two machine names on one rig (`PARLEY_MACHINE`, separate roots), sharing one checkout file. Enrol each with its own line.
2. The roster shows `infra@laptop` and `infra@server`, each with its line. The file is byte for byte unchanged.
3. Accept a new line for `infra@laptop`: only its line changes.
4. From the broker's machine, accept for `infra@server`: not written; it stays pending. Accept on the server through a window over the tunnel: written there, and reaches the broker.
5. **By hand**: a real second machine with a real SSH tunnel, a reboot, and systemd lingering. #103 never ran these.

## 4. Withdrawal, against round 5 of #103

Withdraw `laptop` from `acme` with `beta` kept. After each step, `acme`'s node offers nothing from `laptop`, and `beta`'s still offers it:

1. Withdraw from `beta` too, then enrol into `beta` only.
2. Move the folder and enrol into `beta` from the new path.
3. Accept a held ownership answer from before the withdrawal: not applied, says so.
4. Purge in `acme`, then start a session for `beta`: no row in `acme`.
5. Pull a commit adding text anywhere in `.mcp.json`, including a `parley-acme` entry: not obeyed.
6. With a session running in both, withdraw from `acme`: within a minute its acts in `acme` are refused with the reason, and owed work there stays open and flagged.
7. Enrol back into `acme`: same agent, earlier conversations remain.

## 5. A tunnel-only machine

1. A root with no projects. `parley enroll <folder> --into acme --broker <address>`, then a wrong name: refused, nothing recorded.
2. `parley up --keep-trying`. Stop the broker for a minute, then restart it: node and session rejoin with nothing done by a person.
3. Add a second project by address, and start the agent: one process, one launch token, reachable and woken in both.
4. **By hand, on a throwaway machine or container**: `install.sh --agent-only` and `install.ps1 -AgentOnly`. Never on the owner's machine: it stops the live broker.

## 6. The move

Fixture: repositories in no, one and two projects, one with different names, one unreadable, one with other servers and a byte-order mark, one with old permission rules.

1. `--move`: shows the plan and `git status` shows nothing changed.
2. `--move --apply`: the expected repositories move, and others are left and reported. Other servers, unknown keys, byte-order mark and line endings are kept.
3. Every agent attaches as itself. Row counts of messages and conversations are identical before and after.
4. Run it again: nothing changes.
5. Kill between the registry write and the file write, then rerun: finished, nothing doubled.
6. A second machine pulls the moved file unmoved: it says it has no memberships, and enrolling under the same name rejoins as the same agent.
7. **By hand, on a throwaway machine or container**: `install.sh --migrate --yes` and `install.ps1 -Migrate -Yes` on the fixture: agents attach right after the restart, with no period of being unenrolled. Without yes and with nobody to ask: the plan is shown, nothing changes, and the install completes.
8. **By hand, last**: on a copy of the owner's real `node.json` and repositories, `--move` only, and read the plan. The apply on the live machine is the owner's to run.

## Checks

- `SC-006`: a test that writes `PARLEY_BROKER`, `PARLEY_PROJECT` and a changed `parleyAgentId` into a checkout's file, and sees no connection made and no name taken.
- A mutation for each new guard, watched failing first. A test must never call a command that installs something.
- `pwsh scripts/test.ps1 -Category Smoke`, and the full run on the final commit.
