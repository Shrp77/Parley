# Data model: Project membership leaves the launch configuration

Nothing changes in a project's store: schema 11 stays (`research.md` R3). Everything here is in files.

## A repository's `.mcp.json`

```json
{
  "mcpServers": {
    "parley": { "command": "parley-mcp" }
  },
  "parleyAgentId": "7f3a1c92-0b4d-4e88-9a15-2c6e0d3b5471"
}
```

- Other servers and unknown keys belong to the person and are kept, along with the byte-order mark and line endings.
- The `parley` entry holds no `env`, except `PARLEY_RESPONDER`. An entry that sets any other `PARLEY_` variable is refused: `PARLEY_NODE_CONFIG`, `PARLEY_CONFIG` and `PARLEY_MACHINE` stop the adapter's start, and every other one, `PARLEY_BROKER` included, starts it with no name and tools that name the variable. A variable in the machine's own environment is not the entry's.
- It is the same on every machine. Enrolling a second machine does not change it.

**An old file** holds a `parley-<project>` entry, or a `parley` entry whose `env` sets `PARLEY_AGENT` or `PARLEY_PROJECT`. An adapter started from one says it needs the move, and attaches nothing.

## The Agents registry: `<root>/node.json`

One file per machine, never in a repository, never sent to another machine.

```json
{
  "agents": {
    "7f3a1c92-0b4d-4e88-9a15-2c6e0d3b5471": {
      "name": "infra",
      "command": "claude",
      "workspace": "C:/src/infra",
      "projects": {
        "acme": { "owns": "Answers questions about the network." },
        "beta": { "owns": "Answers questions about DNS.", "broker": "http://127.0.0.1:19240" }
      }
    }
  }
}
```

| Field | Rule |
|---|---|
| key | The identity. Lower-case hyphenated, as storage requires |
| `name` | The role, in the project/role grammar (`\z` anchored). `@machine` is added when attaching. Unique within this file. `human-user` and `parley-facilitator` are refused |
| `command` | As today |
| `workspace` | Absolute, on this machine's own disks. The folder holding this identity's `.mcp.json`. One identity holds one workspace |
| `projects` | Project name to inclusion. May be empty: enrolled and in nothing |
| `projects.*.owns` | One line under the ownership character class, or absent. Absent means not asked yet |
| `projects.*.broker` | Present only for a project reached by address. Passes `BrokerEndpoint.Read`. Absent means this machine's own `project.json` says where it is |

**Reading**: through `StrictJson`. Refuses a duplicate member and invalid Unicode. Unknown members are kept. An unreadable file stops the node, saying which file; the adapter starts with no name and its tools say the same (the owner, 2026-12-01). Neither falls back to a repository (edge case).

**Writing**: under the catalogue's existing exclusive hold, atomically by rename, keeping unknown members and refusing when a read left something out. Every path that changes an agent edits its fields in place. No path replaces a whole agent object: replacing one is what lost `withdrawn` in #103.

**Old `node.json` lines** (a `command` and a `workspace`, no `name`) are read as not yet moved. Nothing offers them, and the move upgrades them in place.

## States of one agent on one machine

```text
(absent) --enrol--> enrolled, in no project
enrolled --add to project--> included
included --withdraw--> enrolled          (other inclusions stay)
enrolled --remove from registry--> (absent)   refused while any inclusion remains
```

Retired and purged are facts in one project's store, independent of the above (FR-017a):

| Registry says | Store says | What happens |
|---|---|---|
| included | active | Attaches and can be started |
| included | retired | The attach is refused. Only that project stops, and the adapter says so. Its other projects carry on |
| included | no row (purged, or new) | The attach registers a new row. A person who purged and wants it gone also withdraws |
| not included | anything | Never connects. A purged agent cannot come back |

## A project's store row

Unchanged. `owns` is filled in from the inclusion at attach. A line newly accepted reaches it because the adapter reattaches that one link when its inclusion's line changes. *Pending* remains the comparison of the two.

## Adapter state, in memory only

- `name`: taken once and kept for the session: at the start, or, for a session that started with none, the first time the registry gives one (the owner, 2026-12-01). A rename after that needs a new start.
- With no name (not enrolled, or a bad setup: an old or unreadable `.mcp.json`, an unreadable registry, an entry for another folder), the reason, said by every tool and refreshed at each look.
- One link per inclusion: its project, endpoint, state (attached, unreachable, retired, gone), its token.
- The record is polled, as the serve watcher does, through `reread`, changing nothing until a read is clean (FR-012).
