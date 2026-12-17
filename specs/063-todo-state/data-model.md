# Data model: 063 to-do state

No stored data changes. One derived value:

- **TodoEnding** (derived, `Parley.Client.Rendering`): `Kind` (Done, Answered, Acknowledged, Closed,
  ClosedWithConversation, Settled, Blocked), `AtUtc` (the exchange's `ClosedUtc`), `SettledBy` (exchange, for Settled), `Agent` (the agent that handed the to-do over).
  Exists only for a closed exchange whose group is `todo-N`.
