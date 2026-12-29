# Feature Specification: One command connects a computer to Parley on another one

**Feature Branch**: `082-connect`
**Created**: 2026-12-29
**Status**: Draft. The person chose this on 2026-12-29 (exchange #487), before the *Add a computer* page is built
**Input**: The person, 2026-12-29: "An "Add Computer" button which opens up the instructions (or better yet takes the user through a
wizard?) to add a computer to Parley?" The drawn step *Connect* had four parts, and one line that nobody can read.
**Builds on**: a machine that only runs agents (`autostart install --agent-only`), and enrolment by address (SPEC.md §4.1.2).

## Why

Agents on a second computer reach Parley through an SSH tunnel. Today the person makes a key, copies half of it to the other computer
by a different command on every system, opens the tunnel, keeps a window open, finds out how to start it again after a restart, and
gives the address of each project by hand. Each of these can go wrong, and only somebody technical can tell which did.

In these documents **devbox** is the computer Parley's broker runs on, and **laptop** the one that is added.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Connect with one command (Priority: P1)

On laptop a person types `parley connect you@devbox`. It asks for the password of devbox, and says which projects laptop can now
reach.

**Independent Test**: from a computer with no key and no connection, one command and one password later, `parley enroll . --into
storefront` puts an agent in a project of devbox, with no address given.

**Acceptance Scenarios**:

1. **Given** SSH on devbox and Parley on both, **When** the person connects and gives the password once, **Then** every project of devbox is
   listed, and one that does not answer now is named.
2. **Given** it is connected, **When** `parley enroll . --into storefront` is run, **Then** Parley knows where storefront is.
3. **Given** it was connected before, **When** the same command is run again, **Then** nothing is doubled, projects made since then are
   added, and it says so.
4. **Given** a first sign-in, **Then** the person is shown devbox's fingerprint and decides, as SSH itself asks it. Parley never answers for them.

### User Story 2 - It stays connected (Priority: P1)

Laptop restarts, sleeps, or changes network. The person does nothing, and its agents are there again.

**Independent Test**: end the SSH process, and separately the whole node. Both times the projects answer again with nobody typing.

**Acceptance Scenarios**:

1. **Given** Parley's node runs on laptop, **When** the connection ends, **Then** it is opened again, sooner at first and then at most every 30 seconds.
2. **Given** a restart and a sign-in, **Then** the connection comes back with the node, with no window.
3. **Given** the node ends, **Then** no SSH process of it is left behind.

### User Story 3 - It says what is wrong, and what to do (Priority: P1)

**Acceptance Scenarios**: each of these has its own sentence and its own next step: SSH is not on this computer; the name is not known on this
network; nothing answers there; the password or the account was wrong; devbox has no Parley, or one too old for this; devbox speaks another
protocol; no project is there yet; devbox's fingerprint is not the one that was accepted before; a project of that name is here already.

### User Story 4 - Take it back (Priority: P2)

Laptop is lost or sold. On devbox the person takes its access away, without having laptop.

**Acceptance Scenarios**:

1. **Given** devbox, **When** the person runs `parley connect --list`, **Then** each computer that was given access is there, by name, with since when.
2. **When** they run `parley connect --remove laptop` there, **Then** its key no longer signs in, and every other line of the file is as it was.
3. **Given** laptop, **When** they run `parley connect --remove devbox` there, **Then** it stops connecting, and it says that devbox still knows the
   key and how to take it out.

### Edge Cases

- Port 19100 on laptop is taken, by a broker of its own or a second connection: another port is used, and nobody has to know it.
- devbox on Windows with an administrator's account: Windows reads the keys from another file, and refuses it unless only administrators may change it.
- The account's name or the computer's name is not a plain name: it is refused before anything is run.
- The answer from devbox is damaged, very large, or not from Parley: nothing of it is kept.
- Two people run it at the same time on devbox: no line of either is lost.

## Requirements *(mandatory)*

- **FR-001**: `parley connect <account>@<computer>` MUST make a key of its own for that computer when there is none, give devbox its open half,
  record the connection, and check every project of devbox through it.
- **FR-002**: It MUST ask for access once, and once more only when SSH ended the first try over the keys it offered; the password is asked for by SSH itself and by nothing else. Parley MUST NOT read, keep or log a password.
- **FR-003**: The key MUST do nothing on devbox but reach Parley's own ports there: no command, no terminal and no other port. SSH cannot refuse one key a socket file that leads back to laptop, so the documents say so and name the server setting that does.
- **FR-004**: devbox MUST write the key itself, by Parley's own command there, and MUST NOT need a command that is written for one system.
- **FR-005**: The machine's node MUST keep the connections it has a record of open, and end them when it ends.
- **FR-006**: `parley enroll --into <project>` MUST find a project that a connection reaches. A name that this machine describes itself, or that two
  connections reach, MUST NOT be guessed at.
- **FR-007**: No file of SSH that a person keeps MUST be rewritten beyond Parley's own lines, and those MUST be recognised by a mark of their own.
- **FR-008**: What a remote computer says MUST be checked as data from outside: its size, its shape, project names and ports.
- **FR-009**: Brokers MUST go on binding loopback only (SPEC.md §16). Nothing here opens a port of Parley.
- **FR-010**: Everything said MUST be plain words with the next step, and MUST be true on Windows, macOS and Linux.
- **FR-011**: It MUST be possible to list and take back access on devbox, and to end a connection on laptop.

## Success Criteria

- **SC-001**: From a computer with Parley on it, connecting takes one command and one password.
- **SC-002**: After a restart of laptop its agents are back within a minute of signing in, with nothing typed.
- **SC-003**: With the key alone, nobody can run a command on devbox or reach another of its ports.
- **SC-004**: Each failure of Story 3 is told apart, by a test. Those a server must take part in are made with a real SSH server.

## Assumptions

- SSH is turned on on devbox by the person. The page says how. Parley does not turn it on, because it opens devbox to its network.
- Both computers have the same protocol of Parley.
- Whoever reaches a broker's port can do nearly everything Parley can (SPEC.md §16). A key that only reaches the ports is therefore much less than
  a sign-in, and still something to look after.
- The page, *Add a computer*, comes after this and uses it. Its steps *Connect* and *Add an agent* are drawn again first.
