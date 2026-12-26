-- Migration 018. Upgrades a schema 17 store in place and keeps every row (SPEC.md 9.2).
--
-- A Result may hand the person steps in order (SPEC.md 5.3, feature 075). Only the first is opened as an exchange; the rest
-- are held here, under the open Request they follow, until it ends. Two new tables, and no row of another is touched.

-- One step the person is not asked for yet. It is no exchange: nobody owes it, nothing counts it, and it cannot be ended.
-- Its conversation and its agent are the exchange's, read through the key, so a move needs nothing here.
CREATE TABLE held_steps (
  exchange_id     INTEGER NOT NULL REFERENCES exchanges(id) ON DELETE CASCADE,
  position        INTEGER NOT NULL CHECK (position >= 1),
  line            TEXT    NOT NULL CHECK (length(line) BETWEEN 1 AND 300),
  -- The exchange whose Result handed it over, which names the to-do's group when it is opened. Not a key: the exchange may be
  -- purged, as a group's may.
  result_exchange INTEGER NOT NULL CHECK (result_exchange >= 1),

  PRIMARY KEY (exchange_id, position)
) STRICT;

-- What the message that ended a step tells its agent: the step opened next, and those that were not handed over. The words
-- are the agent's own. It goes with the message.
CREATE TABLE step_notes (
  message_id      INTEGER NOT NULL REFERENCES messages(id) ON DELETE CASCADE,
  position        INTEGER NOT NULL CHECK (position >= 1),
  line            TEXT    NOT NULL CHECK (length(line) BETWEEN 1 AND 300),
  -- Set on the first line alone, when it was opened.
  opened_exchange INTEGER CHECK (opened_exchange >= 1),

  PRIMARY KEY (message_id, position),
  CHECK (opened_exchange IS NULL OR position = 1)
) STRICT;

CREATE TRIGGER tr_a_step_is_held_under_an_open_request_to_the_person BEFORE INSERT ON held_steps
WHEN NOT EXISTS (SELECT 1 FROM exchanges AS e
                   JOIN agents AS a ON a.name = e.requester
                   JOIN agents AS p ON p.name = e.receiver
                  WHERE e.id = NEW.exchange_id
                    AND e.state = 'OPEN'
                    AND a.adapter NOT IN ('parley-console', 'parley-facilitator')
                    AND p.adapter = 'parley-console')
BEGIN
  SELECT RAISE(ABORT, 'a step is held only under an agent''s open request to the person');
END;

CREATE TRIGGER tr_a_held_step_stays_as_it_was BEFORE UPDATE ON held_steps
BEGIN
  SELECT RAISE(ABORT, 'a held step is taken or held, never changed');
END;

-- Whatever closes an exchange takes its steps first, in the same write.
CREATE TRIGGER tr_a_closed_exchange_holds_no_steps BEFORE UPDATE OF state ON exchanges
WHEN NEW.state = 'CLOSED' AND EXISTS (SELECT 1 FROM held_steps WHERE exchange_id = NEW.id)
BEGIN
  SELECT RAISE(ABORT, 'a closed exchange holds no steps');
END;
