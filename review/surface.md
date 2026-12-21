# Lens 3: API surface and maintainability

Part of [the review gate](README.md).

## What is medium or above

- The wire contract or a public surface disagreeing with SPEC.md or the proto. Which side changes is a decision, not an
  assumption: say so, and put it to the owner when it changes behaviour.
- An instruction, a tool description or a refusal sentence that would lead an agent or a person to do the wrong thing.
- Documentation that contradicts the code: SPEC, README, `docs/`, plugin commands and skills, install script output,
  `.specify/memory/constitution.md`. A doc promising a screen, a report or a guarantee nothing provides is medium.
- A rule in CLAUDE.md or `surfaces/` that the code breaks.

Low: a wrong word that misleads nobody, a stale citation, a comment out of place, and a missing test: a guard that no
test catches when removed, where the code itself is right.

## How to probe

- **Read a document end to end against the code**, not a line at a time; the ledger names which documents earlier runs
  read, so pick ones it does not.
- **Mutate to check a test's claim**: turn the guard off with a change that compiles and watch the test fail.
- When a fix rewords a document, check every other document that says the same thing: a sweep that misses one is
  what the next run finds.

## Settled by the owner

- The fetch destination rule stays.
- The person may be the agent a roadmap item is for; Parley may not.
- Only local storage.
- **Parley is not addressable** by agents for now; agents ask the person directly.
- **A turn-cost report, in US dollars, comes after #94** as its own feature. Until then the docs say the cost is
  recorded and shown nowhere.
- **Credential references are not built yet.** SPEC §12 and the docs say so; building `env:` and `file:` is a later
  feature.
- **No deployment setting for the resume policy, the request and clarification caps or the flag thresholds.**
  SPEC states the fixed behaviour (a restart wakes nobody; nothing is capped; 15 minutes and 4 hours). The code's
  internal resume option, which nothing configures, is not a finding.
- **A start failure is written to the node's own output**; the broker is not told and `agents()` does not show it. The one
  exception is a start that fails because the agent's setup is wrong: the node tells the broker why, and the person's screens say it (feature 065).
- The review rules live in this folder, not in CLAUDE.md.
- **Missing tests are not findings** (owner, 2026-11-27, exchange #62). A guard that is right in the code but that no
  test catches when removed is recorded as low; it does not block and does not reset a count. A test that asserts
  something false, or a document that contradicts the code, is still medium.
- The lows triaged in the ledger's 2026-10-29 entry as moot or by design stay that way.
- **The terminal's key check guards against ordinary toolkit calls** (owner, 2026-11-02): a key-handling override, an
  event subscription, a key or hot-key binding on a view, a binding the surface adds to a view it owns, and an
  application-wide binding. A way past it that only a deliberate trick reaches, such as reflection or
  `AddEventHandler`, is low.
- **A gap in the key check is medium only when shipped code shows it** (owner, 2026-11-02): a key in the code as
  shipped that runs something other than what the surface names, or a plain character that acts. A route past the
  check that no shipped code takes is low, recorded for later.
