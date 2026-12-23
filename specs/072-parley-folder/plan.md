# Plan 072: the .parley folder

Spec: [spec.md](spec.md). Decided by the person in exchange #109 (project `all-agents`): text and fetched files both go in
`.parley/`; `.parley/peers.md` is committed; fetched files stay out of git through `.parley/files/.gitignore`.

## Where it lives

| Part | Files |
|---|---|
| The frame and enrolment's writes | `src/Parley.Setup/EnrollmentPlan.cs`, `Enrolment.cs`, `EnrollCommand.cs` |
| The fetch default and refusal | `src/Parley.Mcp/ParleyTools.cs` (`FileFetch`, `NotADestination`), `RepositoryPaths.cs` |
| The server instructions | `src/Parley.Mcp/ParleyInstructions.cs` |
| The plugin | `plugins/parley/commands/write-peers.md`, `setup.md`, `setup-many.md`, `status.md`, `README.md`, `skills/parley-operator/SKILL.md` |
| What surfaces say | `src/Parley.Cli/Program.cs` (help), `src/Parley.Terminal/Adding.cs`, `src/Parley.Web/Pages/Projects/Enrol.cshtml` |
| The rules | `SPEC.md` §4.1.2, §10.1 (`file_fetch`), §13; `docs/*`; `README.md`; this repository's own `CLAUDE.md` |

No protocol message, schema or migration changes. The wire changes only in `file_fetch`'s `to`, which becomes optional.

## Three texts, each in one place

- **The pointer** (`EnrollmentPlan.Pointer`), at most 200 bytes, written under the existing heading so a reader still finds
  it as the Peers section:

  ```markdown
  ## Peers

  Other repositories' agents are reachable through Parley: read `.parley/peers.md` before you send or answer a Parley request.
  ```

- **The frame** (`EnrollmentPlan.Frame`, now `.parley/peers.md`'s text), about 950 bytes: the draft in exchange #108,
  without the roster placeholder. It keeps the paragraphs the server instructions lose past Claude Code's 4096-character cut
  (reading an exchange, handing over a file) and drops the two the instructions already say before it (the inbox is pull;
  to-dos). `ThePeersFrameIsOneFrameTests` keeps comparing it with the block in `write-peers.md`.
- **The files folder's ignore** (`ParleyFolder.FilesIgnore`): `*` then `!.gitignore`, so the folder's own rule is the one
  committed file in it.

## Enrolment

`EnrollmentPlan.Describe` decides from what is on disk, as now, with three notes in its existing `"<file>: <what>"` form:

1. **Instructions file.** No file: create it with the pointer. A file without a `## Peers` heading: append the pointer
   (matching its line endings, as the frame is appended today). A file whose Peers section is the pointer already: nothing.
   A file with any other Peers section: nothing, and the note says "instructions: has an older ## Peers section; run
   /parley:write-peers to move it to .parley/peers.md". Enrolment still never rewrites a section it cannot read line by
   line (spec FR-006).
2. **`.parley/peers.md`.** Missing: create it with the frame. Present: left as found (the command owns refreshing it).
3. **`.parley/files/.gitignore`.** Missing: create it. Present: left as found.

Writing follows the instructions file's path: `Enrolment.WriteAsync` and `AddAsync` hold each file with the existing link
refusal and publish it with `LocalOpen.Publish`. `.parley` and `.parley/files` are created the way `LockAsync` makes its
folder: `LocalOpen.Folder` first, create only when Missing, and refuse a link or a folder off this machine with the
existing declining sentence. All of it happens under the same lock, so no lock file lands in a checkout.

Withdrawing still writes no repository file (SPEC §4.1.2); `AgentWithdrawal.TheFiles`' sentence stays true.

The terminal's add path named `CLAUDE.md` always while `parley enroll` and the web page choose `CLAUDE.md` or `AGENTS.md`.
That was older than this feature, and is changed here: the terminal asks `EnrollCommand.InstructionsFile` both to describe
and to write, so every surface puts the pointer where SPEC §4.1.2 says.

## The command moves an old section

`/parley:write-peers` becomes "write or refresh `.parley/peers.md`":

1. If the instructions file holds a Peers section that is not the pointer, read it line by line: lines of any Parley frame
   (today's or an older one), the placeholder, and roster lines (`` - `name` says it owns ``) are Parley's; every other
   line is the project's. Show the person the project's lines and any line it cannot place.
2. Write `.parley/peers.md` as the frame followed by the project's lines, word for word; replace the section with the
   pointer; make `.parley/files/.gitignore` if missing.
3. If the section is already the pointer, refresh only the frame part of `.parley/peers.md`, keeping its other lines.

The roster is no longer written anywhere: the command no longer calls `parley_agents` to fill one in. `status.md`'s check
"Does the Peers section match the roster?" becomes "Is the pointer there, and does `.parley/peers.md` hold today's frame?".

## The fetch

- `to` becomes optional in the tool's schema and `FileFetchInAsync`. Empty means `.parley/files/`, an existing-folder
  destination, so the placed name is kept as for any folder.
- Before resolving a default destination, the adapter makes `.parley/files/` as enrolment does (folder checks, no link)
  and writes `.parley/files/.gitignore` if it is missing, so a repository not yet enrolled again still keeps fetched files
  out of git. A `.gitignore` already there is never written over.
- `NotADestination` refuses a part equal to `.parley` at any depth (ordinal, ignoring case, matched as a whole part so the
  `.parley-<guid>.fetching` temporary names are untouched) unless it is the first part, the second is `files` and a file
  name follows. A nested `sub/.parley/files/x.md` is refused: only the root's files folder is given the ignore file. The
  refusal is the existing `notadestination` code and sentence, with `.parley` named in the tool's description and SPEC
  §10.1's list as "`.parley`, except its `files` folder".
- The temporary `.parley-<guid>.fetching` file is made beside the destination as today, so a default fetch's temporary
  lands in `.parley/files/` and is ignored too.
- `RepositoryPaths.Resolve` already refuses a link on any existing part of the path; the gap where `CreateDirectory` makes a
  missing folder (`ParleyTools.cs:1898`) is closed for `.parley` by making those folders first with the checks above.

## The server instructions

One sentence at the end of the opening paragraph, before every bullet, so it covers answering as well as sending:
"Before you send or answer a request, read `.parley/peers.md` if your repository has one." It ends well inside the first
4096 characters, and `ServerInstructionsTests` holds it there.

## This repository

Its `CLAUDE.md` Peers section (the frame with the placeholder) becomes the pointer, and `.parley/peers.md` the frame. The
CLAUDE.md rule "Never add a committed Peers block to this file" stays true: no roster is committed.

## Tests (watched failing first)

- `EnrollmentPlanTests`: pointer on a new file and appended to one without a section; an older section left with the note;
  the pointer section left alone; `.parley/peers.md` and `.parley/files/.gitignore` created when missing and never written
  over; twice changes nothing.
- `Enrolment` write tests: `.parley` as a file, as a link, `.parley/files` as a link: declined, nothing written.
- `FileToolTests`: no `to` writes to `.parley/files/<name>` and makes the ignore; an existing ignore kept; `.parley/peers.md`,
  `.parley/x.md`, `.parley/files` itself and `.PARLEY/peers.md` refused; `.parley-notes/x.md` allowed; a linked `.parley`
  refused.
- `ThePeersFrameIsOneFrameTests` and `PluginTests`' Peers block test, rewritten for the new block (no roster lines).
- `ServerInstructionsTests`: the phrase before 4096.
- A git test: after a default fetch, `git status --porcelain` lists nothing under `.parley/files/` (skipped where git is
  missing).

## Version

`VersionPrefix` minor bump (0.77.0 after 070's 0.76.0): enrolment writes different files and `file_fetch`'s contract
changes. Protocol version unchanged (the tool's argument is the adapter's, not the broker's wire). After the merge, tell
the agent that asked in exchange #108 the version, so repositories run `/parley:write-peers` again.

## Where the build departed from this plan

Recorded as the code forced or settled them, so the plan and the code agree.

- **One folder helper, in `Parley.Configuration`** (`ParleyFolder`): the folder's names, the ignore text, `Make` (the
  folder checks) and `MakeFiles` (both folders and the ignore file). Enrolment and the adapter both make the folder, and the
  adapter may not reference `Parley.Setup`, so the checks live where both can reach them. The ignore text is
  `ParleyFolder.FilesIgnore` alone; `EnrollmentPlan` keeps no copy of it.
- **`EnrollmentPlan.Describe` takes what is already there as two arguments** (`hasPeersFile`, `hasFilesIgnore`), asked by
  `Enrolment.ParleyFilesThere` under the lock, so the plan stays a pure function. `RepositoryPlan` gains `PeersFile` and
  `FilesIgnore` (null when the file is left as found).
- **A `.parley` or `.parley/files` that is a link, a file or off this machine is declined with a sentence, and the rest of
  the enrolment goes on**, as a linked instructions file is. Nothing is written in or through the refused folder; the
  launch configuration and the pointer are still written.
- **A fetch naming a path in `.parley/files/` makes the folder as a default fetch does** (checks and ignore file), not
  only a fetch with no destination, so the plain create no longer makes a `.parley` with no ignore file.
- **`parley enroll`'s closing steps name `/parley:write-peers` only for a repository whose plan said it has an older
  section** (`EnrollmentPlan.OlderPeersNote`). The paragraph about reading the roster once at the end is gone: no roster is
  written, so there is no order to keep.
- **The terminal and the web console say the same sentences.** They show no standard output, so `EnrolmentOutcome.Notices`
  carries what asks something of the person, filled by the command beside what it prints: the older-section note and every
  declined write (a `.parley` or `.parley/files` that is a link, a file or off this machine; a linked instructions file).
  The terminal puts them on the message line after Alt+f and Alt+a; the console's run result shows them, and no longer goes
  straight back to the agents while there are any.
- **The frame was written here**, from FR-003 and the paragraphs this plan keeps; the draft in exchange #108 was not read
  for it. It is 1,015 bytes and starts `# Peers`, since it is a file of its own.
- **The ignore-everything edge case** (a repository's own `.gitignore` ignoring `.parley/`) is handled by the command,
  which asks `git check-ignore` and tells the person; enrolment does not check it.
- **This repository also gets `.parley/files/.gitignore`**, as enrolment would write it.
- **Version 0.77.0** as planned, though this branch was cut at 0.75.0 before 070's 0.76.0 merged.
