# Standing constraints

The full wording of the constraints CLAUDE.md lists in a line each. Read the one you touch before any change that comes near
it. `.specify/memory/constitution.md` restates them for Spec Kit; this file and CLAUDE.md win where they differ.

These are the premises. A change that contradicts one is a design change, not an
implementation detail, and needs to be argued.

- **The protocol is the product; the transport is disposable.** If a platform ships native
  cross-session messaging, Parley should run over it. Keep the transport behind an interface.
- **Terseness is a security control.** A message's hard limit (512,000 characters) is a
  context-poisoning defence, held by the broker in UTF-16 units and again in the schema (in code points) so no
  code path can route around it; changing the schema's bound is a table rebuild. Past the soft limit (16,000) a message is delivered and its
  sender told. The numbers are the owner's decision and a recorded reduction in the control;
  every message's length is recorded so they can be judged (SPEC.md §17 question 16).
  - **Exception: `agents.owns` has no bound by default**. The constraint
    stays in storage and stands down at its top, so a deployment may reinstate one. The
    character class that stops a roster entry breaking, hiding or reordering its own line is
    not relaxed. This is a recorded reduction in the control: until evidence exists, a roster
    may be the largest thing an agent reads.
  - **Exception: roadmap text has no bound by default**. Nothing in a
    roadmap is read by an agent; an item that is sent travels in a Request and keeps the limit.
    The line-breaking character class is not relaxed. Sizes are recorded so a bound can be
    set from evidence.
- **No agent has authority over another.** No orchestrator, no lead. Two asymmetries exist
  and are bounded:
  - **The operator** (a person) holds the §10.2 operations.
  - **The facilitator** is Parley, a participant the broker provides in
    every project. It may ask a question, send a reply a person wrote (recorded as theirs),
    and propose and agree that its own conversation is done. It has no operator operation, is
    never the person seated, never receives anybody's work, and may not assign, direct,
    prioritise, close or override work. It adds who asks, never what asking can do. **Auto
    Accept** (on by default) makes an agent's answer to the ownership question its ownership
    line with no person in the loop, recorded as `automatic` and reviewable on every surface.
- **A roadmap is the person's, never an agent's plan**. An agent may
  only propose one; a person confirms, edits and declines it. No agent operation reads,
  changes or marks done a roadmap, and the facilitator may not propose or confirm one. Work
  reaches an agent as a request from the person, one item at a time.
- **A person's line to an agent is a new Request, except a reply to a question the person
  chose to answer.** That reply is a Clarify on the question's exchange (SPEC §5.6); no surface
  infers which question. The replying agent says in `settles` which of its own questions to the
  person the words of a new Request settled; the broker closes those `settled` and writes no
  message on them. The agent, never the broker or a surface, decides a question is answered.
- **Nothing times out.** An exchange that stops moving is flagged to the person. A
  conversation ends by consensus of the participants asked, or by a person.
- **Credentials are references, never values.** `env:`, `keychain:`, `file:`. The broker
  resolves them at invocation and never persists or logs them. **Not built yet**: nothing takes a
  credential today (SPEC §12); this is the rule for when something does.
- **No network bind; tunnel only.** All three gRPC services share one port, so a reachable
  port is the control plane (`Export`, `Purge`, `Start`) with no authentication
  on the wire (§16). Brokers bind loopback. The supported remote path is an SSH port-forward, which `parley connect` makes
  and the far machine's node keeps open (SPEC §4.1.3). An agent there is included by the forward's local address, kept in that machine's
  Agents registry: `parley enroll <folder> --into <project>` finds it, and `--broker <address>` gives one of another tunnel.
  `PARLEY_BROKER` points the terminal and the web console at it. A hand-edited non-loopback endpoint in
  `project.json` is permitted by §16 and warned about on every broker start.
- **A store has one broker.** `StoreLock` is taken before anything else touches the store; a
  second launcher says so and exits. The lock file is never deleted on release, only by
  `project remove --destroy`.
- **The plugin ships no MCP server configuration.** Claude Code keeps a plugin's configuration
  in user scope, so a bundled server would start in every folder a person opens, enrolled or not. A
  repository's own entry says Parley runs there, its machine's Agents registry gives the name, and the
  whole trust model rests on that. An
  integration for another client belongs beside `plugins/parley`, not inside `src`.
