-- Migration 012. Upgrades a schema 11 store in place and keeps every row (SPEC.md 9.2).
--
-- A project's coordinator and the roadmap checks the person sent (SPEC.md 5.7). The coordinator is the one agent the
-- person named to merge what the agents answered about a roadmap into one proposal. It is given nothing an agent lacks:
-- the only difference is that the merge Request reaches it. Only a person writes either table.

-- One row at most, because a project has at most one coordinator. Cleared by deleting the row. A purge of the agent takes
-- the row with it (the cascade), and retiring it deletes it (tr_a_retired_agent_coordinates_nothing): a retired agent can
-- be sent nothing, and reinstating it does not make it coordinator again.
CREATE TABLE coordinator (
  id          INTEGER PRIMARY KEY CHECK (id = 1),
  agent       TEXT    NOT NULL REFERENCES agents(name) ON DELETE CASCADE,
  named_utc   TEXT    NOT NULL CHECK (unixepoch(named_utc) IS NOT NULL)
) STRICT;

-- An active agent, and never the person or Parley: the person does not send themselves the merge, and Parley receives
-- nobody's work (principle 2.11). Update is covered too, because a rename moves the row to the agent's new name.
CREATE TRIGGER tr_the_coordinator_is_an_active_agent
BEFORE INSERT ON coordinator
WHEN NOT EXISTS (SELECT 1 FROM agents
                  WHERE name = NEW.agent AND status = 'active'
                    AND role NOT IN ('human-user', 'parley-facilitator'))
BEGIN
  SELECT RAISE(ABORT, 'the coordinator is an active agent, never the person or Parley');
END;

CREATE TRIGGER tr_the_coordinator_is_an_active_agent_on_update
BEFORE UPDATE OF agent ON coordinator
WHEN NOT EXISTS (SELECT 1 FROM agents
                  WHERE name = NEW.agent AND status = 'active'
                    AND role NOT IN ('human-user', 'parley-facilitator'))
BEGIN
  SELECT RAISE(ABORT, 'the coordinator is an active agent, never the person or Parley');
END;

CREATE TRIGGER tr_a_retired_agent_coordinates_nothing
AFTER UPDATE OF status ON agents
WHEN NEW.status <> 'active'
BEGIN
  DELETE FROM coordinator WHERE agent = NEW.name;
END;

-- A roadmap check the person sent (SPEC.md 5.7), recorded after its Requests were sent. With the merge on, `opening` is the
-- merge's words the person was shown when they sent it; the broker sends them to the coordinator, followed by every answer
-- quoted, once nothing the check asked is still waited on. The conversation's own record ends it: a destroy, a purge or
-- retention that removes the conversation removes the check.
CREATE TABLE roadmap_checks (
  conversation_id  TEXT    PRIMARY KEY REFERENCES conversations(id) ON DELETE CASCADE,
  roadmap_id       INTEGER NOT NULL REFERENCES roadmaps(id),
  merge            INTEGER NOT NULL CHECK (merge IN (0, 1)),
  opening          TEXT    CHECK (opening IS NULL OR length(opening) BETWEEN 1 AND 512000),
  -- The merge Request's exchange, once sent. Not a foreign key, as a roadmap's proposer is not one: a purge deletes the
  -- exchanges of a conversation before the conversation itself, and the check goes with the conversation.
  merged_exchange  INTEGER CHECK (merged_exchange IS NULL OR merged_exchange >= 1),
  -- Why the merge was not sent when it was due. A word the surfaces say in a sentence; cleared when it is sent.
  merge_problem    TEXT    CHECK (merge_problem IS NULL
                                  OR merge_problem IN ('no_coordinator', 'too_long', 'conversation_closed', 'refused')),
  created_utc      TEXT    NOT NULL CHECK (unixepoch(created_utc) IS NOT NULL),

  CHECK ((merge = 1) = (opening IS NOT NULL)),
  CHECK (merge = 1 OR (merged_exchange IS NULL AND merge_problem IS NULL)),
  CHECK (merged_exchange IS NULL OR merge_problem IS NULL)
) STRICT;

-- Sent once (FR-009): a check merged is never merged again, by any writer.
CREATE TRIGGER tr_a_check_is_merged_once
BEFORE UPDATE OF merged_exchange ON roadmap_checks
WHEN OLD.merged_exchange IS NOT NULL
BEGIN
  SELECT RAISE(ABORT, 'a roadmap check is merged once');
END;

-- What the person authorised when they sent it does not change after.
CREATE TRIGGER tr_a_check_keeps_what_was_sent
BEFORE UPDATE OF conversation_id, roadmap_id, merge, opening ON roadmap_checks
BEGIN
  SELECT RAISE(ABORT, 'a roadmap check keeps what the person sent');
END;

-- The Requests the check sent, one row each: each the person's Request, wherever a move has taken it since. Waited on while
-- open and its receiver is active.
CREATE TABLE roadmap_check_asked (
  exchange_id      INTEGER PRIMARY KEY REFERENCES exchanges(id) ON DELETE CASCADE,
  conversation_id  TEXT    NOT NULL REFERENCES roadmap_checks(conversation_id) ON DELETE CASCADE
) STRICT;

CREATE INDEX ix_roadmap_check_asked_check ON roadmap_check_asked(conversation_id);

CREATE TRIGGER tr_a_check_asks_with_the_persons_requests
BEFORE INSERT ON roadmap_check_asked
WHEN NOT EXISTS (SELECT 1 FROM exchanges
                  WHERE id = NEW.exchange_id
                    AND substr(requester, 1, instr(requester, '@') - 1) = 'human-user')
BEGIN
  SELECT RAISE(ABORT, 'a roadmap check asks only with the person''s Requests');
END;
