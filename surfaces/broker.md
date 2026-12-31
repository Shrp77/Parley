# The broker, the node and the store

Read this before changing how an exchange, a conversation, a seat, a turn, a project or a stored file behaves, or anything
that writes a project's or a repository's files. How a placed file is shown is in [web-console.md](web-console.md). The reasoning
is in `SPEC.md`, the feature's `research.md` and git.

## Seats

The broker provides two participants in every project, neither with a machine:
`human-user@<project>` (the person; never retired, purged or released) and
`parley-facilitator@<project>`.

- The role `human-user` and the adapter `parley-console` are tied in both directions: `Attach`
  refuses either without the other, enrolment refuses the role, and storage refuses the pair
  apart. Surfaces act as the person with no join and no typed name. No operator operation acts
  on the seat.
- Presence is an open connection (§4.0), never a flag a surface keeps. A surface drops its
  stream after 20 idle minutes; the seat itself persists. A message to an away person is
  answered `WITH_THE_PERSON`.
- An agent a node starts carries `PARLEY_LAUNCH_TOKEN`. One attached without it is *open
  outside Parley*: it cannot be woken or started (§11.7). The token is not a credential.

## Exchanges, turns and names

- **Only the person moves an exchange** (`move_exchanges`, SPEC §5.0), in `ConversationMoveRepository` and nowhere else. A
  whole exchange goes, all or none, and a Request to a role goes whole; a surface keeps a send to several whole, since the broker has no record of one. A move wakes nobody, so its handler must not nudge;
  an agent on open work is told by a move notice at its next collection. A spin-off's link (`spin_off`) is recorded before
  its first Request is sent. A list's ` - spinoff from <parent>` is display only: `row.Id` stays the name.
- **Message payloads are inert data** (§13). Addressing is never parsed out of a payload: an
  `@agent` completion is a chip recorded beside the text and removed at the send. An ownership
  discussion is recognised by its conversation identifier, never by a marker in a payload.
- **Accepting an ownership line writes it to this machine's inclusion in the Agents registry first,
  then records it** (`record_ownership`). With no inclusion it creates none and says so. It never
  writes `agents.owns`, which is filled from the registry on attach, so *pending* is a comparison of
  two observations.
- **Turns.** The node reports each turn's start and end (`Nodes.ReportTurn`). Running turns
  live in the broker's memory, not a table. An older node reads as *unknown*, never *stopped*.
  A permission-refused stop is flagged at once.
- **Waiting for memory** (SPEC.md §11.6). `WorkQueue` decides, `MemoryGate` owns the machine's one queue, and the broker only
  holds what the node says. An agent's turn, its heavy command and that of a session opened beside it are up to three entries
  under one agent: `OfAgent` joins them. What an agent is said to be doing goes by `MemoryHolds.HeldBy`, never `AnyFor`.
  `parley_heavy.py` decides what is heavy, and every failure on that path lets the command run.
  `CommandWatch` measures what a command took and `LearntMemory` keeps it by kind and role, so an amount shown for waiting work is
  `WorkQueue.NeededFor`'s, never the machine's own.
- Start a plugin hook's Python only through `hooks/python.sh`. The `python` in a WindowsApps folder makes the Windows service
  AppXSvc keep memory on every start, and the hooks run after every round of tool calls.
- **Names use one grammar.** `ProjectName` and the role half of `AgentName` are the same
  expression, anchored with `\z` (`$` matches before a trailing line feed in .NET).
  `Parley.Core.NameCorrection` is the only place it is corrected as typed; a space becomes a
  hyphen.

## Projects and the files they keep

- **A deployment is a root with a folder per project** under `<root>/projects/`, holding
  `project.json` and `parley.db`. Naming a project creates it. There is no `--db`, `--listen`
  or `PARLEY_DB`. Ports come from a band (19100–19355) claimed under an exclusive hold on
  `ports.json`. The serve watcher polls through `reread` and changes nothing until a read is
  clean.
- **Project files are written atomically** (rename), preserving unknown keys, byte-order mark
  and line endings, and refusing when anything was left out of a read. That is `project.json` and
  `settings.json`, through `ProjectFolder.Commit`; `node.json` is written by
  `Enrolment.OverwriteRegistryAsync` and by the move's atomic replace, both keeping unknown keys, the byte-order
  mark and the line endings, and both refusing a result over 1 MiB (`Enrolment.RefuseTooLarge`) before anything is
  written. `.mcp.json` has three writers, all keeping unknown keys: enrolment writes in place, only when its plan
  changes something, with the platform's line ending and no byte-order mark; the move replaces the file whole,
  keeping its line endings, byte-order mark and mode;
  `parley repair` writes as the move does, from the registry, and its entry holds only the command and the responder.
  `.agents/mcp_config.json`, for an agent whose runner is Antigravity (`runners.md`), has one writer, enrolment, on both
  its paths (`parley enroll` and an include, and the terminal's add through `Enrolment.AddAsync`), by `.mcp.json`'s
  enrolment rules, under the registry lock, refusing a `.agents` that is a link, a file or off this machine. The move and
  `parley repair` do not write it, and nothing removes it: leaving, forgetting, retiring and purging leave it, as they
  leave `.mcp.json`. The node (`SetupWatch`) and the repair's check read it by one rule, `RunnerServers`: an agent whose
  runner's file is missing or has no `parley` server with a command is not set up and is not started.
  A repository's `.parley` folder has two writers in code, both through `ParleyFolder` (Parley.Configuration) and both
  create-only: enrolment writes `.parley/peers.md` and `.parley/files/.gitignore` under the registry lock, and the adapter
  makes the files folder and its ignore for a fetch; neither writes through a link or over a file already there. The
  plugin's `/parley:write-peers` is a third, run by an agent from the command's text: it rewrites `.parley/peers.md`'s
  frame (keeping the project's lines), writes `.parley/files/.gitignore` if it is missing, replaces an older Peers
  section in the instructions file with the pointer line, and adds the pointer where there is no section. `ports.json` keeps unknown keys and writes the platform's
  line ending. A fix that relaxes a
  reader must be checked against every writer that reads through it.

## The store

- Schema 1 is fixed and every change is a new migration; the files and their names are in `src/Parley.Store`.
- A migration that rebuilds a table other tables reference by key (016 and 017 rebuild `exchanges`) starts with the line
  `-- parley: rebuilds a referenced table`. The migrator then runs it with foreign keys off and checks every key before it
  commits. The migrator touches no trigger: the migration itself drops and recreates every trigger of another table that
  reads the rebuilt one, listed from `sqlite_schema` when it is written.
- Feature 027, session-owned delivery, is not committed yet. Its plan predates that rule and must move its schema change into
  migration 020.

## What a person may do to an agent, and what an agent may read

- **A person's stop** (SPEC.md §10.2) lasts until they start the agent. The node waits for the turn however long it runs,
  unless told not to (`now`). It ends a process, never work.
- **Why an agent is held is one column**, `agents.held_for`: `person` (their stop), `restart` (the safe restart, over at the
  broker's next start), `move` (over when the move ends) or `owed` (held no more, its start not yet asked for). Each is lifted
  only by its own end, so none of them lifts a person's stop. It is honoured at the one place the broker asks a node to start
  an agent (`BrokerRuntime.Ask`).
- **A stop holds in every project.** One process serves them and no broker sees another's store, so each tells its nodes whom
  the person stopped, and the node (`StoppedHere`) starts nobody while any of them says so. A broker that is away keeps its word; a project removed from this machine
  loses it, since nothing there could end the stop (`StoppedHere.Forget`). A surface ends the stop in every
  project and asks for the start in the last (`AgentActing`).
- **Background work** is held in the broker's memory, names beside the count, and nothing is stored (SPEC.md §11.6).
- **Which conversations an agent is at work on is one pure rule**, `ConversationWork` over `AgentAtWork` in `Parley.Core`
  (`specs/080-working-state/`). The broker reads it for the list, its filter and the archive acts, and every surface for the
  conversation it shows. Write no second rule for *busy*. `AgentAtWork.BusyOf` says *unknown* where nobody reports the turns: that
  claims no work and leaves nothing from an archive, and it also keeps a page from saying *Finished*.
- **What ended background work was for is `LinkedWorkMemory`**, in memory and bounded. It goes by when a turn began and by a
  report's sequence number, never by a time that passed. Running turns, background work, the agent's words and what ended are changed and read
  under `_workGate`, or a reader could see a helper that neither runs nor ended, and archive its conversation.
- **A node reports only changes**, so the end of a wait for a turn that never begins has to be said: `ResidentAgent` says
  `turn_over` as the turn ends, or once `TakesItUpWithin` has passed with nothing running and no turn.
- **The list asks the store the same few questions however long it is** (`OperatorConsole.DescribeWorkAsync`): no query per row.
- **Agents read the exchange history** with `read_exchange` and `search_history`. A read is a bounded, framed record that
  changes nothing, and the person is shown each reader (SPEC.md §5.8).
- **The person's `find`** (`FindRepository`, SPEC.md §10.2, `specs/084-find/`) shares `HistoryRepository.HasEveryWord` with the agents' search, so a word means the same
  in both. It reads 100 messages at a time and looks at the clock between, holds the gate for about 1.5 seconds (0.3 while the person types), and at most one such run longer, and records nothing.

## To-dos, the coordinator and roadmaps

- **A Result's to-dos** (`todos` on `parley_result`) each open as an exchange from the agent to the person in group
  `todo-<N>`, and are ended by the person with one press: *Mark done* (their own done Result, Alt+d in the terminal) or
  *Close* (`close_request`, Alt+t); after the person's reply its agent may also end it with a closing note
  (`accept_reply`, SPEC.md §5.6), and while it waits on them take the to-do back with a reason (`withdraw`). Ending the last thing the person owes or is owed in a conversation any of these ways but a withdrawal is
  their yes to a closure poll there waiting on them, in the same write (SPEC.md §5.0). How a to-do ended is drawn on the to-do's
  entry, and the messages that only said so are not drawn (`TodoEndings`, SPEC.md §5.3). A to-do the broker refuses never
  costs the Result: the reply names it with why.
- **To-dos in order** (`todos_in_order`, SPEC.md §5.3): only the first is an exchange. The rest are rows of `held_steps` under
  it, counted by nothing. Whatever closes an exchange takes its steps in the same write, before it saves, or storage
  refuses (`tr_a_closed_exchange_holds_no_steps`); a new way for an exchange to end decides whether it opens the next, and the
  agent is told of every step that was not (`StepsAfter`, in the reply when it ended the exchange itself, and always
  kept with the message in `step_notes`, which `read_exchange` gives back). Whatever puts a step in a reply to an agent sizes and
  cuts it with `StepLines`, never with `Length`: `SayOutcome.WithinOneReply`, `RequestOutcome.With`, `CollectInboxAsync` and
  `HistoryRepository.ReadExchangeAsync`. What is cut is counted. A collection leaves mail for the next one before it cuts a step that ended.
- **The coordinator gains no operation.** The person names one agent per project. A roadmap check sent with the merge on is
  recorded by the broker, which sends the coordinator the person's words and every answer quoted once nothing the check asked
  is waited on, at most once, attributed `parley:merge` (SPEC.md §5.7). Quoting the answers unseen is a recorded reduction the
  owner chose. A coordinator that runs the roadmap is a later feature. Every surface marks the coordinator's row.
- **Archiving a roadmap changes nothing but its place in the list.** Deleting takes only an archived roadmap, with its title
  typed (compared by the broker too), keeps every conversation, and never reuses its number (SPEC.md §5.7).

## Moving a repository to the Agents registry

What makes a checkout set up has one rule, `CheckoutSetup.Read`, which the adapter and the node both use, so the node can say why
an agent it did not start would have had no name (SPEC.md §11.6). A missing `parley` entry is not a reason: the adapter may be
configured for the person.
Where this machine's registry already holds the agent and only its file is wrong, `parley repair <agent>` puts the file right;
the move would put it back in projects the person has taken it out of. An agent whose client started with no adapter is
replaced at its next start once the file is right (`NodeCommand.StartAsync`).

A repository from before membership left `.mcp.json` is moved with `parley enroll --move`, then `--apply`, or by
`install.ps1 -Migrate -Yes`. The plugin's hook finds the agent through `parley waiting` with no agent.
