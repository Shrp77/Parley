# The projects, and why they sit where they do

What each project is for and why, what may depend on what, and how the surfaces divide the work. Read it before
moving code between projects, adding a project or adding an operation.

- **src/Parley.Core** — Domain vocabulary and the broker contracts. No I/O, no package dependencies — a
  `using` that pulls I/O in is a review finding. Holds IParleyBrokerClient (SPEC §10.2, what a broker
  owes an operator). WorkspacePath is string comparison on purpose: the broker compares workspaces from
  machines it is not on.
- **src/Parley.Store** — SQLite via Dapper: ParleyDatabase, SchemaMigrator, WriteScope and the
  repositories.
- **src/Parley.Broker** — Orchestration. Broker holds the agent operations (§10.1); OperatorConsole holds
  the operator operations (§10.2). Knows nothing of transports or adapters.
- **src/Parley.Transport** — gRPC contract generated from proto/parley.proto. No hand-written code.
- **src/Parley.Server** — The broker process (§4): the only thing that opens the database.
- **src/Parley.Configuration** — The project manifest (§4.1) and the node catalogue: where they live and
  what they hold. Read by both Parley.Cli and Parley.Mcp, written only through Parley.Setup (ProjectCommand for
  the manifest; `broker.md` names the writers of the rest). Also where a path may be looked up: OffMachineLinks (no link off this machine),
  LocalOpen (on Windows, a path an agent chose opened part by part, so a link swapped in mid-lookup is
  never followed) and LocalStorage (only this machine's own disks); and where a JSON file somebody else
  wrote is parsed: StrictJson, which refuses a member named twice and text that is not valid Unicode. RunnerServers says
  which file a runner reads its servers from. It also holds
  ParleyFolder, which makes a repository's `.parley` and `.parley/files` folders and the ignore file in the second.
  Enrolment and the adapter (Parley.Mcp, for a fetch) both use it; it lives here because Parley.Mcp may not
  reference Parley.Setup.
- **src/Parley.Setup** — What a person does to a machine: enrolling a repository, naming projects,
  resolving per-machine paths, the autostart entry, withdrawing an agent. Shared by `parley`,
  `parley-terminal` and the web console, which run the same commands in process. A broker client
  (Transport), never a store.
- **src/Parley.Client** — What a client needs to show a deployment and seat a person: views, transcript
  and visibility derivations, seating, SeatVoice (drains and records delivery in one act). References
  Transport and Configuration only.
- **src/Parley.Terminal** — `parley-terminal`, the terminal surface, on Terminal.Gui v2. Its own tool
  because Windows cannot replace a running executable and the terminal changes far more often than the
  broker. `parley terminal` forwards the raw command line to it. Its BuildIdentity is its own.
- **src/Parley.Web** — The operator web console (§10.2), a client of the broker. Razor Pages. ConsoleHost
  is the single place the host is built and names its own assembly as an application part.
- **src/Parley.WebUi** — `parley-web-ui`: only a way to start ConsoleHost. `serve --with-web-ui` starts
  it as a child process, does not wait on it or restart it, and ends it with the broker. A web UI that
  cannot start leaves the broker serving and says so.
- **src/Parley.Cli** — `parley`: the broker's tool and the command line.
- **src/Parley.Headless** — The node: starts and supervises agents (ResidentAgent, InvocationCommand).
- **src/Parley.Mcp** — `parley-mcp`, the agent's adapter.
- **src/FilePlacement.cs and src/InboxCollection.cs** — Source files linked into several projects
  (Parley.Client, Parley.Mcp and tests), not a project: the transport holds no hand-written code.
- **tests/** — A project for most source projects; `building.md` has the notes.
- **tools/Parley.Screens** — `parley-screens`, not shipped: the web console's screenshots, from a broker
  and console of its own in a temp folder. A round is rounds/&lt;name&gt;/scenario.json and shots.json; its
  README says how. The one project that references the broker and the console together, which is why it
  is not in src.
- **plugins/parley** — The Claude Code integration. .claude-plugin/marketplace.json is its catalogue.

## What may depend on what

**Dependency rules, each enforced by a graph walk (`GraphTests`) or a source scan:**

- No route to SQLite from Parley.Client, Parley.Web, Parley.Terminal or Parley.Setup, walked
  transitively. Parley.Core has no dependencies at all.
- Parley.Configuration reaches neither a store nor the transport.
- Parley.Mcp references neither Parley.Broker nor Parley.Setup.
- `Parley.Core.Tests` does not reference Parley.Store. `Parley.Spec.Tests` references neither
  Core nor Store. `Parley.Client.Tests` does not reference Microsoft.AspNetCore.Mvc.Testing.
  The absent dependency is the point in each.

**Agent operations and operator operations live on different types.** The naming convention
in §10.2 (`force_conclude` is not `conclude`) is too thin alone.

- In process, an adapter is handed a `Broker`, which has no operator operation.
  `SurfaceBoundaryTests` enumerates its public surface and fails when it grows.
- On the wire they are separate gRPC services: adapters bind `Agents`; `Operators` and `Nodes`
  are others. `AgentsCannotSetTheirOwnLineTests` matches by word, not exact name, so an
  operation added under a new name is still caught.
- `Agents` replies never carry turn information. `AgentsCannotSeeTurnsTests` holds it.

## Surfaces

Every operator operation is available on the terminal and the web UI (the command line keeps the few named below),
and `DriftTests` asserts both screens bind every `BrokerClient` operation. Everything a person
does to a deployment is the terminal's, and the web console also creates a project, enrols repositories, and retires,
reinstates and purges agents; a project is removed or renamed only in the terminal. Renaming is two steps, removing it and naming the new one, which
leave the conversations in the old store and every machine's Agents registry naming the old project until each withdraws it.
The command line keeps `serve`, `up`, `autostart`, `broker`, `agents`, `room` (which the plugin's hook asks),
`use`, `project list`, `enroll`, `connect`, `repair`, `registry`, `open`, `waiting`, `files`, `web-ui` and `terminal`
(the last two start their own tools); every other operator verb exits 64 and names the terminal.

`parley broker start|stop|restart [--safe]` (all-agents exchange #56) acts on the autostart entry's broker alone; `--safe`
holds every agent (`RestartHold`), waits for their turns and stops it (SPEC.md §14). `parley-broker.ps1` and `.sh` only call it and the next one.

`parley agents [list|start|stop|restart|start-anyway] <agent>...|--all` (all-agents exchange #57) acts on an agent in every
project of this machine's it is in, and only where the act can be undone (SPEC.md §10.2). A project on another broker is named, not
acted on, and with `PARLEY_BROKER` set it refuses. `parley broker status` and `log` read.

**Start, Stop and Restart are decided and done in one place** (`specs/079-stop-the-ticked-agents/`), for the web console, the terminal and
the command line. `AgentActs` says which agents an act reaches, why each other one is left alone, and every word of the question. `AgentActing` reads
every project again when the act arrives, decides again by the same rule, acts in each project that lists the agent, and says by name
what was done, what was not and which project could not be asked. A surface chooses the agents and draws; it writes no such rule or sentence of its own.
`AgentProjects` finds the projects that serve one agent, by its identity and never by its name. No screen stops or restarts the
broker (the owner, exchange #411).

`parley connect <account>@<computer>` (`specs/082-connect/`, SPEC §4.1.3) is typed on the computer that is added. It has the other one run
`connect --accept` over SSH, whose whole answer is one line after `parley-connect `; a new way to fail there goes into that answer, never into an exit
code. `ConnectionKeeper` in the machine's node keeps one `ssh -N` for each entry of `connections.json`. `scripts/try-connect.ps1` tries all of it with a
real SSH server and runs only on GitHub's machines: never turn SSH on on a person's computer for a test.

`parley repair [<agent>...]` (the owner, 2026-12-18) puts an enrolled agent's `.mcp.json` right by the agent's name, then starts
it unless the person stopped it; with no name it lists this machine's agents to choose from. The registry is the truth and is never written; a project only
an old file names is left out, and a file that says it is another agent is left for the person. An agent Parley started is refused it.

- Destructive acts need a description plus a deliberate act, usually a typed name. Retiring,
  reinstating and purging an agent are one implementation, `AgentWithdrawal` in Parley.Setup (the words, the
  typed name, what it owes, the broker's act, then this machine's inclusion of it in that one project in the Agents
  registry, touching no repository file), and the
  terminal and the web console both call it; neither calls the broker's operation itself
  (`WithdrawingIsOneImplementationTests`). In the terminal `Retire`, `Reinstate` and `Purge` appear in exactly
  one file, which contains the typed-name prompt;
  the `destroy` argument in one other; `ForceConclude` and `Prune` each in one
  file carrying its door. `SurfaceTests` enforces it, and a helper whose name merely contains
  one of those words fails it.
- `EveryActionHasADoorTests` fails when an action is performed and unlinked, linked and not
  performed, or done on a POST and described on no GET.
- Project membership belongs to the machine (§4.1.2). A repository's `.mcp.json` holds `parleyAgentId`
  and one `parley` entry with no settings, and no surface writes a project, broker address, machine,
  role or ownership line to a repository. Each machine's Agents registry (`node.json`) is keyed by the
  identity and holds the agent's one name, how to start it, and its inclusions: per project, an
  ownership line and any broker address. One adapter serves all of a checkout's projects on a machine;
  its tools take an optional `project`, and with several, an act that names none is refused. The name is
  only what is shown: the adapter reports the identity on attach as a label, never authority, and an
  attach with the same identity on the same machine under a new name renames the agent, and from a new folder moves
  it (§4.1.1).
- No surface writes a launch configuration for an agent whose machine is not this one.
