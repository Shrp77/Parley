# Tasks: Say why an agent that is not set up is doing nothing

## Phase 1: the command

- [x] T001 Decide what an enrolled agent's file needs, and write only that file (`Move.Repair.cs`)
- [x] T002 Names, the numbered list, the words, the refusal inside an agent (`RepairCommand.cs`)
- [x] T003 The verb, and starting the agent afterwards (`Program.cs`)
- [x] T004 The adapter's refusal names `parley repair <agent>` (`ServerOptions.cs`)
- [x] T005 SPEC.md §4.1.2, the docs, the operator skill, the version

- [x] T005a A process started without Parley is replaced once its file is right (`NodeCommand.cs`)

## Phase 2: the node

- [x] T006 The node reads the checkout by the adapter's rule before a turn, and spends none while it is wrong
- [x] T007 Report it to every project that starts the agent; the broker holds it and gives it on the registry row
- [x] T008 Start the agent once the setup is right and work waits
- [x] T009 The uncommitted-move note

## Phase 3: the screens, after the owner approves mockups

- [x] T010 The web console
- [x] T011 The terminal and `parley agents`

### What the screens settled that the mockups did not

- One banner for each machine and reason, naming every agent it holds, with one command for all of them.
- The conversation's notice is said before the agent collects the message, since an agent with no name collects none.
- At the end of a conversation in the terminal the steps open with `Alt+y`: the mockup's `Alt+l` already goes to a linked
  conversation there, and `Alt+h` starts everything held up on the agents pane.
- A missing `parley` entry in `.mcp.json` is no reason: the adapter may be configured for the person, and takes its name.
- Enrolment waits longer for a start than the broker waits for the node's reading, or it would call a start it made refused.
- A person's Restart of a working agent whose file has gone wrong is not made, and is answered with the reason. The agent goes on
  working, unless a stop was already waiting for its turn to end.
- An agent held when its node loses its broker is asked to start again at the next join, since nobody heard the file put right.
- The node reads the last commit's `.mcp.json` itself for the uncommitted-move note and never runs git: the agent writes that
  folder, and git follows what it finds there. A linked worktree has no note.
- `parley enroll .` is what a person whose folder moved is told to run, so `enroll` takes a folder relative to the current one.
