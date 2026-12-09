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
