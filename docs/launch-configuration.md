# The launch configuration, and what each reader owes

This is not a wire contract. Nothing here crosses a transport or reaches a broker. `.mcp.json` is a
file in a repository, often committed, edited by hand as often as by a tool. Several programs read
it and a person reads it, and when they disagree the usual result is a deleted configuration. So
each reader owes the rules below.

## The file

```jsonc
{
  "parleyAgentId": "7f0c…",                 // what this repository is; one per repository
  "mcpServers": {
    "parley": {                             // the one entry, the same on every machine
      "command": "parley-mcp"
    },
    "some-other-server": { }                // never touched, never counted, never removed
  }
}
```

The file says only which agent the repository is. It names no project, no machine, no broker
address, no agent name and no ownership line, because it is committed and every machine with a copy
reads it. A commit cannot add a machine to a project, take one out, rename an agent or point it at
another broker.

Everything else is in each machine's Agents registry, `node.json` at the machine's root, found by
the identity: what the agent is called on this machine, how and where to start it, and which
projects it is in, with an ownership line for each project and an address for a project reached
by one. The registry is never in a repository and never sent to another machine.

`parleyAgentId` sits beside `mcpServers`, not inside an entry. It belongs to the repository. It is
minted the first time the repository is enrolled and kept after that.

**The identity is what an agent is. The name is only what is shown for it.** The agent's server
reports the identity when it attaches, so an agent can be renamed and keep everything it was party
to: `parley enroll --rename <folder> --name <role>` changes the name in this machine's registry, and
each project sees the new name the next time the agent starts. The identity is a label. It is not a
credential and it lets nobody attach who could not already.

## A file from before the registry

An older file holds an entry per project, `parley-<project>`, or a `parley` entry whose `env` sets
`PARLEY_AGENT` or `PARLEY_PROJECT`. Those entries held this machine's memberships. Nothing obeys
them now: an adapter started from such a file says it needs the move and attaches nothing, and
enrolling refuses it with `this file names projects, so it is from before this version. Run
'parley enroll --move' first`. The move carries the memberships into the registry and leaves the
file with one `parley` entry.

## How a repository is enrolled

```text
parley enroll <folder> [--name <role>]           enrol a checkout on this machine, in no project
parley enroll <folder> --into <project>          include it in a project, enrolling it first if need be
parley enroll <folder> --leave <project>         take this machine's agent out of one project
parley enroll --rename <folder> --name <role>    give it a new name on this machine
parley enroll --forget <folder>                  remove it from this machine's registry
parley enroll <dir> [--into <project>] [--all | --none] [--describe]
                                                 offer the repositories in a folder of checkouts
```

The terminal's Add an agent and Enroll agents from folders, and the web console's Register an
agent, Pick an agent already on this machine and Include in a project, run the same enrolment.

For each repository, enrolling:

1. Mints `parleyAgentId` if the file has none, and adds the plain `parley` entry if it has none,
   leaving every other server as it was. A file that already has both is not written.
2. Records the agent in this machine's registry, under one name. That is the consent to start it:
   a peer's request in a project it is in can then start it with nobody watching.
3. With `--into`, includes it in that project and starts it once so that it registers there.
   Including an agent already enrolled asks for nothing the registry holds, and changes no
   repository file.
4. Appends a `## Peers` block to the repository's instructions file if it has none. A `## Peers`
   section already there is never rewritten.

The whole set is checked before anything is written. Two repositories with one name, two names
over one folder, a folder that is not there, a folder not on this machine's own disks, and a name
the registry would refuse all stop the run with nothing changed. A name is unique on a machine; a
name another checkout here holds is refused and the holder named.

`--leave` takes this machine's agent out of one project and leaves its name, its other projects
and the repository alone. `--forget` is refused while the agent is still in a project.

## What every reader owes

1. **Read the identity, and nothing else, as the repository's word.** What an agent is called and
   which projects it is in come from this machine's registry.
2. **Recognise an old file and say so.** An entry keyed `parley-<project>`, or a `parley` entry
   naming an agent or a project, is a file to move, not one to obey or tidy.
3. **Distinguish three states.** Not enrolled here, enrolled here, and could not be read. The third
   is not the first.
4. **Never write at the `parley` key when the entry there is not ours.** An entry is ours when it
   carries a Parley variable or runs `parley-mcp`. Refuse and name the key.
5. **Leave every other server alone**, including when the file is rewritten. Count them in the note
   so a person can see they survived.
6. **Refuse what cannot be merged into.** A non-object `mcpServers`, a server named twice,
   unreadable JSON, a non-object root.

## What is said when enrolling stops

Each refusal names its cause, because each sends a person somewhere different.

| Situation | What is said |
|---|---|
| The file names projects | `this file names projects, so it is from before this version. Run 'parley enroll --move' first` |
| The key is held by a stranger | `there is already a server called 'parley' that this did not write. Rename it or remove it first; enrolling would replace it` |
| A name another checkout here holds | `another agent on this machine is already called 'inventory', at /src/stock. Choose another name, or rename that one first.` |
| A different name for an agent already enrolled | `this agent is already called 'inventory' on this machine. Include it under that name, or rename it first.` |
| Two repositories, one name | `agent 'inventory' is also used by agents[0]. Two repositories sharing a name means either may collect the other's mail` |
| Two names, one folder | `workspace is also claimed by agents[0]. One directory cannot be two agents: it has one identity` |
| Not on this machine's own disks | `agents[0]: /home/you/Dropbox/orders is on Dropbox. Parley keeps its work only on this machine's own disks: move it to a local folder.` |
| Forgetting an agent still in a project | `it is still in 'alpha' on this machine. Take it out of each first.` |
