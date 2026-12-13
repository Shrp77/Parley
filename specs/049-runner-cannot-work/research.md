# Research: how Claude Code says it cannot work

Read on 2026-12-09 from this machine's Claude Code session transcripts (version 2.1.339), which record each
failed turn. 41 failed turns were found. Each is an assistant message the runner made itself (`"model":
"<synthetic>"`, `"isApiErrorMessage": true`), so it can be told apart from anything the model wrote. The reason is
in the message's own `error` field, never only in its text.

## The forms seen

| `error` | `apiErrorParams` | Text (as drawn) | Seen |
|---|---|---|---|
| `authentication_failed` | `{"login_expired": true}` | Login reached its time limit · Please run /login | 1 (the 2026-12-07 outage) |
| `authentication_failed` | none | Failed to authenticate: this login reached its time limit and cannot be renewed. Run `claude /login` … | 6 |
| `rate_limit` | `rate_limit_info` with `status: "rejected"`, `resetsAt` (Unix seconds), `rateLimitType` (`seven_day`, `seven_day_overage_included`) | You've hit your weekly limit · resets Nov 28, 5am (America/New_York) | 25 |
| `rate_limit` | none | You've hit your limit · resets 12pm (America/New_York) | 9 |

No out-of-credit failure was found, so its `error` value is unconfirmed. The plan must confirm it from the runner
before building on it, and until then treat an unrecognised `error` as an ordinary failed turn (FR-002).

## What follows for the plan

- **Recognise by `error`, not by text.** The text changes with the runner's wording and the person's time zone. The
  `error` kind and `apiErrorParams` are structured. This keeps SPEC.md §13 (payloads are inert): the decision never
  reads anything the model wrote.
- **A usage limit's reset time is exact** when `rate_limit_info.resetsAt` is present, so the node tries again then
  (FR-007). Without it, the text's "resets 12pm (zone)" is for showing only. It is not parsed into a time; the node
  falls back to the growing interval.
- **These records are the transcript's.** The node reads the runner's stream-json output, not the transcript. The
  plan must confirm the same `error` and `apiErrorParams` reach that stream (in the assistant event, the result event,
  or both) before relying on them, by running the runner against a signed-out profile or a recorded stream.
- **The runner text is somebody else's text**: neutralised and cut to one line before it is drawn (FR-013).

## Confirmed on the stream a node reads (2026-12-13, Claude Code 2.1.345)

Run as a node runs it (`-p --input-format stream-json --output-format stream-json --verbose`), one turn, against an
empty profile with nobody signed in. It cost nothing. The stream's names differ from the transcript's:

1. An `assistant` line with top-level `"error": "authentication_failed"`, `"is_api_error_message": true`,
   `"api_error": "no_credential"`, `"parent_tool_use_id": null`, its message's `model` `<synthetic>`.
2. A `result` line with `"is_error": true`, `"subtype": "success"`, `"api_error": "no_credential"`,
   `"terminal_reason": "api_error"`, and `result` holding the runner's own text ("Not logged in · Please run /login").

| Question | Decision | Standing |
|---|---|---|
| Sign-in | `error` = `authentication_failed` | Seen on the stream |
| Usage limit | `error` = `rate_limit`; the reset time from a `rate_limit_event` line's `rate_limit_info` (`status` `rejected`, `resetsAt` in Unix seconds) | Seen in transcripts; the stream's line is named in the runner's build, not yet seen |
| Out of credit | `error` = `billing_error` | Named in the runner's build, not seen. If the runner says it some other way, the turn reads as an ordinary failed turn, as today |

**Decision: the reason is the last top-level `assistant` line's `error`, taken only when the turn's `result` is an
error.** An error the runner recovered from inside the turn is followed by an ordinary `assistant` line, which clears
it. A sub-agent's line (`parent_tool_use_id` set) is not this turn's. These are members of the line itself, which no
model text can write, so FR-002 holds by construction.

**Decision: the message is the `result` text of such a turn**, neutralised and cut to 200 characters by the node and
again by the broker. It is the runner's own because the reason is only kept when the runner's error was the last thing
said. An ordinary turn's reply still goes nowhere.

**Decision: trying again belongs to the node, and a try is a restart.** Considered: the broker driving it. One machine
may serve several projects, each with its own broker, and "at most once a minute a machine" can only be kept by the one
node process they share. A running process may hold the old sign-in, so a plain turn on it proves nothing.
**A frozen agent needs no rule of its own**: a freeze stops its process, and the node only tries processes it holds.

**Decision: how the runner stands is the process's fact, not a turn's** (changed from a field on the turn's end while
building phase 2). A turn's end goes only to the project that asked for the turn, so with a checkout in two projects one
could be told of the failure and never of the fix. And a turn that works can run for twenty minutes before it ends.

**Noted: a restart ends background work the agent started**, as a person's restart does. Its sub-agents could not run
either; a background command is lost. Waiting for it instead could hold the agent for good behind a command that never ends.
