# Contracts

## proto (protocol 0.23)

```proto
message ResultRequest {
  ...
  // Things the person must do, one line each (SPEC.md section 5.3). Each opens its own exchange, agent to person.
  repeated string todos = 6;
}

message SayReply {
  ...
  // On a Result with todos, one entry per distinct line, in order.
  repeated TodoOpened todos = 9;
}

message TodoOpened {
  int64 exchange_id = 1;
  string line = 2;
  bool already_open = 3;   // an identical Request to the person was already open; this is that exchange
  string not_opened = 4;   // empty when waiting on the person; otherwise why not, and exchange_id is 0
}
```

## MCP `parley_result`

New parameter `todos: string[]?`. Reply on success:

```json
{ "ok": true, "closed": true,
  "todos_for_the_person": [ { "exchange_id": 81, "todo": "Merge billing PR #152" } ],
  "todos_note": "Each is open and waiting on the person. ..." }
```

An entry that was already open carries `"already_open": true`. One admission refused carries no `exchange_id` and
`"not_opened"`: `you_are_retired`, `conversation_closed`, `too_many_open` (a cap no deployment sets today) or `refused`. The Result is sent either way.
