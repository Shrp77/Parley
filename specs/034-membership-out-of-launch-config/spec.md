# Feature Specification: Project membership leaves the launch configuration

**Feature Branch**: `034-membership-out-of-launch-config`
**Created**: 2026-11-04
**Status**: Draft
**Input**: Owner's decisions, 2026-11-04: project membership is a Parley concern, not a repository concern, so it must not be in `.mcp.json`, which is checked in with source code. One adapter serves every project a checkout is in on that machine. An agent is enrolled once, in one Agents registry, and projects include agents from it. The move is one command that shows its plan first.

## Why

A repository's `.mcp.json` names every project the repository is in, as one `parley-<project>` entry each. That is wrong in three ways:

- **It publishes a deployment's shape.** Anyone who can read the repository learns which projects it belongs to.
- **One file cannot say what each machine decided.** The file is shared, and a machine's memberships, ownership lines and broker addresses are not. PR #103 tried to file them by machine inside the file. Five review rounds kept finding bugs with one cause: asking a shared file what one machine chose.
- **A pull can change what a machine does.** A commit can add a membership or point an agent at another broker.

The need behind #103 stands: one repository's agent on several machines doing different jobs, such as `infra@laptop` answering questions and `infra@server` executing changes.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - One entry, every project (Priority: P1)

A person has a checkout in two projects on one machine. Its `.mcp.json` holds the agent's identity and one `parley` entry, and names neither project. An agent opened there is reachable in both, sees one set of tools, and always knows which project each message came from and which project each of its acts goes to.

**Why this priority**: This is the decision itself. Everything else depends on it.

**Independent Test**: Enrol one checkout in two projects on one machine, open one session, and exchange a message in each. Then search the repository for either project's name.

**Acceptance Scenarios**:

1. **Given** a checkout enrolled in projects `acme` and `beta`, **When** the repository's files are searched, **Then** neither project's name appears because of enrolment.
2. **Given** one session in that checkout, **When** the agent lists who it can talk to, **Then** it sees the participants of both projects, each shown with its project.
3. **Given** mail waiting in both projects, **When** the agent collects, **Then** every message says which project it belongs to.
4. **Given** the same exchange number exists in both projects, **When** the agent replies without saying which project it means, **Then** the reply is refused, names both projects, and nothing is sent to either.
5. **Given** a checkout in exactly one project, **When** the agent acts without naming a project, **Then** the act goes to that project.
6. **Given** one project's broker is down, **When** the agent works in the other project, **Then** that work is unaffected, and an act in the stopped project says that its broker cannot be reached.

---

### User Story 1a - Enrol once, include anywhere (Priority: P1)

A person enrols a checkout once, which gives the agent one name and puts it in the Agents registry. Adding it to a project is then a separate small act: pick it from the registry. No project has to be named to enrol, and adding it to a second project asks for nothing it already knows.

**Why this priority**: It is the owner's request of 2026-10-31. A name per project and a registration per project caused a long chain of findings in PR #94.

**Independent Test**: Enrol a checkout with no project, add it to two projects by picking it from the registry, and confirm it has one name in both and was asked for that name once.

**Acceptance Scenarios**:

1. **Given** a checkout, **When** a person enrols it, **Then** it is in the registry, in no project, and no project had to be named.
2. **Given** an enrolled agent, **When** a person adds it to a project, **Then** they pick it from the registry and are not asked for its name or folder.
3. **Given** an agent in two projects, **When** either project's roster is read, **Then** it has the same name in both.
4. **Given** a person renames the agent in the registry, **When** it next starts and attaches to each of its projects, **Then** it is renamed in each, with nothing it said or was asked lost.
5. **Given** a name another checkout on this machine holds in the registry, **When** a person enrols with that name, **Then** it is refused and names the holder.
6. **Given** an agent is removed from one project, **When** the registry is read, **Then** it is still enrolled and still in its other projects.

---

### User Story 2 - The same repository, a different job on each machine (Priority: P1)

A repository is checked out on a laptop and a server. Each machine is enrolled on its own, with its own ownership line. Both can share one committed `.mcp.json` and neither machine's enrolment changes it, so nothing about either machine reaches the repository.

**Why this priority**: It is the owner's original request.

**Independent Test**: With two machine names on one test rig and one shared checkout file, enrol both with different ownership lines, and confirm that each machine's line reaches the broker and the file is byte for byte unchanged.

**Acceptance Scenarios**:

1. **Given** `infra` is enrolled on `laptop` and on `server`, **When** the roster is read, **Then** `infra@laptop` and `infra@server` each show their own ownership line.
2. **Given** a person accepts a new ownership line for `infra@laptop`, **When** the acceptance completes, **Then** `infra@server`'s line is unchanged and no file in the repository has changed.
3. **Given** the two machines, **When** a peer chooses one, **Then** the roster's lines are all that describe the difference; Parley describes and does not enforce what each may do.
4. **Given** a fresh clone on a new machine, **When** nobody has enrolled it, **Then** an agent opened there is in no project and says so in words, and nothing from the repository enrols it.

---

### User Story 3 - Leaving a project on one machine (Priority: P1)

A person withdraws this machine from one project. Other machines are untouched, the checkout's other projects keep working, and the withdrawal stays in effect until a person enrols again, whatever else happens to the repository or the checkout.

**Why this priority**: Every lasting withdrawal bug in #103 was here. This story is the proof that the design fixed them.

**Independent Test**: Withdraw one machine from one of two projects, then move the checkout, pull a change, restart the node and start a session for the other project. None of these may bring the agent back.

**Acceptance Scenarios**:

1. **Given** `infra` on `laptop` is in `acme` and `beta`, **When** the person withdraws it from `acme`, **Then** this machine's node stops offering it in `acme` and keeps offering it in `beta`, and no file in the repository changes.
2. **Given** that withdrawal, **When** the checkout is moved and enrolled again into `beta`, **Then** it is still not in `acme`.
3. **Given** that withdrawal, **When** a session starts for `beta`, **Then** it does not connect to `acme`, and an agent purged from `acme` does not come back.
4. **Given** that withdrawal, **When** an ownership answer from before the withdrawal is accepted, **Then** the machine stays out of `acme` and the person is told the line was not applied here.
5. **Given** a session is running in both projects, **When** the person withdraws from `acme`, **Then** within one minute it stops being reachable in `acme`, its acts there are refused with the reason, and its work in `beta` carries on.
6. **Given** work that agent still owes in `acme`, **When** it leaves, **Then** the work stays open and is flagged to the person as for any agent that has gone away; nothing times out.
7. **Given** a withdrawal, **When** the person enrols that machine into `acme` again, **Then** it rejoins under the same agent and its earlier conversations remain.

---

### User Story 4 - A machine with only a tunnel (Priority: P2)

A server has Parley's agent tools and a tunnel to a broker on another machine, and no broker of its own. A person enrols it by address. Its record holds the address, and its node starts agents there and keeps trying while the tunnel is down.

**Why this priority**: The server half of the original example usually looks like this, but the single-machine stories work without it.

**Independent Test**: With a broker on one root and a second root that has no projects, enrol by address and have the node start an agent that exchanges a message.

**Acceptance Scenarios**:

1. **Given** a machine with no projects and a reachable broker address, **When** a person enrols into a project and that broker's registry confirms the name, **Then** the membership records the address on this machine only.
2. **Given** the address and the name disagree, **When** the person enrols, **Then** it is refused and nothing is recorded.
3. **Given** the tunnel drops, **When** it returns, **Then** the node and any running session reconnect with no action from a person.
4. **Given** a checkout in a project served here and another reached by address, **When** an agent opens, **Then** both work through the one adapter.

---

### User Story 5 - Moving what already exists (Priority: P2)

A person installs this version on a machine with enrolled repositories and live stores. Memberships, names and ownership lines carry over, no conversation or work in flight is lost, and each repository's file ends up with one entry.

**Why this priority**: Live stores hold work in flight and are kept. Without this story, nobody can adopt the feature.

**Independent Test**: Take a machine fixture with three repositories, in one, two and no projects, run the move, confirm the outcome, then run it again and confirm that nothing changes.

**Acceptance Scenarios**:

1. **Given** a repository with `parley-acme` and `parley-beta` entries, **When** it is moved, **Then** this machine's record holds both memberships with their names, lines and addresses, and the file holds one `parley` entry and its identity.
2. **Given** other servers and unknown keys in that file, **When** it is moved, **Then** they are kept, as are its byte-order mark and line endings.
3. **Given** the file cannot be written, or anything in it cannot be read, **When** it is moved, **Then** it stays as it was, the person is told, and the rest proceed.
4. **Given** a moved repository, **When** agents reattach, **Then** each is the same agent with the same conversations in each project.
5. **Given** a second machine pulls the moved file before it has moved, **When** a person looks, **Then** it is told that it has no memberships and how to enrol again, and enrolling under the same name rejoins as the same agent.

---

### Edge Cases

- **A `.mcp.json` with old entries after the move** is not obeyed. The person is told which entries are ignored and that they name projects in a checked-in file.
- **A checkout that has no identity** cannot be enrolled until one is written, because the record is keyed by identity.
- **Two checkouts with one identity on one machine** stay refused, as a copied repository is today.
- **A hand-edited or unreadable machine record** stops the node saying which file and why. The adapter starts with no name, and every tool says the same (the owner, 2026-12-01). Neither falls back to the repository's file.
- **Two tools writing the record at once** lose neither write.
- **A project removed or renamed** leaves a membership that says its project is gone, and a person withdraws it. Connecting to a project that no longer exists is reported once, not retried loudly.
- **An agent's file operations** name a project, as its messages do, and a file placed in one project is not visible in another.
- **A session started before enrolment** picks up its name the first time the registry gives it one, and keeps it for the session, and picks up a new membership, without being restarted (the owner, 2026-12-01).
- **The client's server approvals and tool permissions** name a server, so entries such as `mcp__parley-acme__*` stop matching after the move. The move must report what a person has to re-approve.

## Requirements *(mandatory)*

### Functional Requirements

**Where things live**

- **FR-001**: A repository's `.mcp.json` MUST hold the agent's identity and one Parley server entry, and MUST NOT name a project, a broker address, a machine, a role or an ownership line.
- **FR-002**: No Parley surface or command may write a project name, a broker address, a machine name or an ownership line to any file in a repository.
- **FR-003**: Each machine MUST hold one Agents registry of its own agents, outside any repository. An entry is keyed by the agent's identity and holds its one name, how to start it and where. A project's store keeps its row for each included agent, filled in when it attaches, because that project's messages, presence and retirement refer to it. That row is not a second place to enrol: nothing is enrolled through a project's store.
- **FR-003a**: Each machine MUST record which projects each of its agents is included in. One inclusion holds the project, the agent's ownership line there, and a broker address when the project is reached by address.
- **FR-004**: The machine's record MUST be the only source of inclusions. Nothing in a repository, and no environment variable set by an entry, can add one, remove one or change where one connects.
- **FR-005**: A surface MUST write only this machine's record. No surface writes another machine's.

**One adapter**

- **FR-006**: One adapter process MUST serve every project the checkout is in on its machine, connecting to each project's broker on its own.
- **FR-007**: The protocol MUST NOT gain a concept of a project. Each broker sees an ordinary attach by an ordinary agent, and no wire message names a project. The project appears only between the adapter and its agent.
- **FR-008**: Everything the agent receives through the adapter MUST state which project it belongs to, including messages, rosters, notices of waiting work, moves and files. Counts in a wake-up notice stay counts, with no words from any message.
- **FR-009**: An act MUST identify its project. When the checkout is in one project it may be left out. Otherwise, an act that does not identify one is refused, naming the candidates, and sends nothing. The adapter MUST NOT infer a project from the name of a recipient or an exchange number.
- **FR-010**: One project's failure MUST NOT affect another's: a broker that is down, refuses the agent, or has retired the agent stops that project only, and the adapter says so.
- **FR-011**: A checkout MUST remain one running process and one launch per machine (SPEC §11.7, §12), whichever projects asked for it.
- **FR-012**: Changes to the record MUST reach a running adapter within one minute, with no restart: a new membership connects, and a withdrawn one disconnects.
- **FR-012a**: Accepting an ownership line MUST NOT restart an agent. The change reaches peers through FR-012's reattach, so the node's restart after a first line accepted automatically is removed. This is one of the two wire changes of this feature; the other is the count of move notices in the answer to how much is waiting, so a collection across projects can say how many wait in a project it did not drain. Neither names a project.
- **FR-013**: A checkout in no project on this machine MUST still start its adapter, which tells the agent in words that it is in none and how a person enrols it.

**Enrolling and withdrawing**

- **FR-014**: Enrolling MUST put the agent in the registry and MUST NOT change the repository beyond creating a missing identity and the single entry when absent. It MUST NOT need a project.
- **FR-014a**: Adding an enrolled agent to a project MUST be a separate act that asks for nothing the registry already holds.
- **FR-015**: A checkout MAY be in several projects on a machine, whether each is served here or reached by address, under one name. Names MUST be unique per machine, and a clash is refused. Across machines the name stays `role@machine`.
- **FR-015a**: An ownership line MUST be per project: one agent in two projects may hold a different line in each. The line is not part of the registry entry.
- **FR-016**: Adding to a project by address MUST confirm against that broker's registry that it serves the named project before recording anything.
- **FR-017**: Withdrawing MUST remove only this machine's inclusion in that project and MUST leave its other inclusions, its registry entry, other machines and the repository alone. A withdrawal holds until a person adds that machine's agent again.
- **FR-017a**: Retire, reinstate and purge MUST stay acts on one project. Removing an agent from the registry MUST be a separate deliberate act, refused while it is still included in a project.
- **FR-018**: Accepting an ownership line MUST write to this machine's record for that inclusion. With no such inclusion, it MUST NOT create one and MUST say so.
- **FR-019**: A node MUST offer, in each project, exactly the agents this machine's record says are included in that project.

**Moving what exists**

- **FR-020**: The move MUST carry over every inclusion, name, ownership line and address readable from this machine's existing entries, and MUST keep every conversation and message. A checkout holding different names in different projects MUST be stopped and asked which name to keep, and the others are renamed through the existing rename, so nothing is lost.
- **FR-021**: The move MUST be safe to repeat, MUST leave a file it cannot fully understand unchanged, and MUST report each repository's outcome and each client approval or permission a person has to redo.
- **FR-022**: The move MUST be one command a person runs, which shows its plan and changes nothing until confirmed. Install MUST NOT edit repositories unless asked to, and MUST otherwise tell the person to run the command. Until it runs, an unmoved checkout's agent is told in words that it is not enrolled and what to run.
- **FR-022a**: The install scripts MUST offer that same move in place, as a named option of the install. It runs after the new tools are installed and before the broker and node restart, so a machine that uses it has no period with unenrolled agents. It shows the plan and asks, unless the person also says yes in advance. A repository it cannot move is left as it was and reported, and the install still completes.
- **FR-023**: After the move, old `parley-<project>` entries MUST NOT be obeyed, and there MUST be only one rule for where membership comes from.

**Spec and documents**

- **FR-024**: `SPEC.md` MUST change first: §4.1 (a catalogue saying nothing about projects, and its argument that a shared registry forces one naming convention), §4.1.1 (identity and names from the launch environment, and a name per project), §12 ("what a project calls a checkout is declared by the checkout"), §12.3, and the rule that accepting a line writes to the repository. The rule that the protocol has no concept of a project stays. `CLAUDE.md`, `docs/` and the plugin's commands and hook MUST state the new rule as the only one.
- **FR-024a**: Every new or changed command and install option MUST be documented where a person looks for it: the command's own help, `README.md`, `docs/configuration.md`, `docs/operating.md`, `docs/launch-configuration.md` and the plugin's setup commands, with the move and the install option given as an upgrade guide. A test MUST hold that each one documented exists and each one that exists is documented.
- **FR-025**: Tool names and instructions an agent reads MUST describe one adapter serving several projects.

### Key Entities

- **Identity**: `parleyAgentId`, committed in the repository. What the agent is. Says nothing about where it runs or which project it is in.
- **Agents registry**: the one place an agent is enrolled. Holds its identity, its one name, and how and where to start it. Never in a repository.
- **Inclusion**: one agent in one project on one machine. Holds the project, its ownership line there and any broker address. Held by that machine.
- **Adapter**: the one process a client starts per checkout. It reads the machine's record and holds one connection per inclusion.
- **Project**: a broker concept grouping agents. Visible to people and to an agent through its adapter, and never on the wire.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: After enrolling a checkout in any number of projects on any number of machines, a search of the repository finds no project name, machine name, broker address or ownership line put there by Parley, and repeating an enrolment changes no repository file.
- **SC-002**: Each of the withdrawal scenarios found in PR #103's fifth review round (a lost record, a moved checkout, a late acceptance, a purged agent returning, a repository file undoing a withdrawal) leaves the agent out of the withdrawn project.
- **SC-003**: An agent in two projects completes a request and reply in each from one session, and in every test case where an exchange number exists in both, it cannot send a reply to the wrong project.
- **SC-004**: Stopping one of two brokers leaves all work through the other unaffected, and the agent is told within one minute.
- **SC-005**: On a machine fixture with repositories in zero, one and two projects, the move keeps every conversation and message, every agent reattaches as itself, and a second run changes nothing.
- **SC-006**: A commit to a repository cannot make any machine join a project, leave one, or connect to a different broker.
- **SC-007**: A person can enrol a second machine in under five minutes without editing a file by hand, tunnel aside.

## Scope

**In scope**: where membership lives; one Agents registry that projects include from; one adapter for several projects; enrolling and withdrawing per machine; machines with only a tunnel; moving existing repositories.

**Out of scope**: enforcing what an agent on a machine may do (the owner's "describe only" stands); setting up tunnels; other clients' integrations beyond what the one entry needs.

## Assumptions

- `parleyAgentId` stays committed: it is what makes a repository the same agent across moves, and it is not a membership. A role name does not belong in the file (FR-001), because it is held in the registry.
- Measured on the owner's machine on 2026-11-04: of 24 enrolled checkouts, 5 are in several projects; none uses different names across projects, no name is held by two checkouts, and all 5 hold different ownership lines per project. So one name per agent should need no renames there, and one line per agent would lose real data (FR-015, FR-015a). This is one machine's evidence.
- An agent's context already bridges projects: one session today holds tools for each. So one adapter gives away no isolation that exists now, and each broker still sees only its own store.
- The client starts one server per entry per session, and a node starts the same client, so one entry gives one adapter. The plan must confirm how a client's approvals and permission rules behave when the entry's name changes.
- Every tool on a machine is one build, so old and new adapters need not work together on one machine.
- Machines upgrade at different times, so a repository's file can reach a machine that has not moved (User Story 5, scenario 5).
- A fresh machine starts with no ownership line and is asked, as a new agent is today. Lines were per machine in the owner's example, so losing the committed copy is the point.
- A broker's address held for a membership stays subject to the no-network-bind rule: the supported remote path is a tunnel.
- From PR #103, the agent-only install, the node that keeps retrying, and the smoke run do not depend on the file's shape and may be reused. Its machine blocks and `withdrawn` list are not carried over.
