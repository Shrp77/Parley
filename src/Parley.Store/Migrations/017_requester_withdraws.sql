-- parley: rebuilds a referenced table
-- Migration 017. Upgrades a schema 16 store in place and keeps every row (SPEC.md 9.2).
--
-- An exchange may close 'withdrawn': an agent's own Request to the person, taken back by the agent with a one-line reason
-- while the person had not replied (SPEC.md 5.6, feature 074). A CHECK cannot be altered, so exchanges is rebuilt as 016
-- does: built beside the old table, copied in id order with every column, the old one dropped and the new one taking its
-- name.
--
-- Other tables reference exchanges by key, so the first line asks the migrator to run this with foreign keys off: with
-- them on, the drop would delete every child row or refuse, and the setting cannot change inside the transaction. The
-- migrator checks every key at the end, inside the transaction, and refuses the migration if any row points at nothing.
--
-- The rename checks every trigger in the schema, so the triggers of other tables that read exchanges are dropped first
-- and created again after from their latest text. The table's own triggers and indexes go with it and are created
-- again after the copy, so the copy fires none of them. tr_an_outcome_has_its_result gains the clause for 'withdrawn'.

CREATE TABLE exchanges_017 (
  id                  INTEGER PRIMARY KEY AUTOINCREMENT,
  pair_key            TEXT    NOT NULL,
  requester           TEXT    NOT NULL REFERENCES agents(name),
  receiver            TEXT    NOT NULL REFERENCES agents(name),
  owed_by             TEXT    NOT NULL REFERENCES agents(name),
  state               TEXT    NOT NULL CHECK (state IN ('OPEN', 'CLOSED')),
  request_group       TEXT
                      CHECK (request_group IS NULL
                             OR (length(request_group) BETWEEN 1 AND 64
                                 AND request_group NOT GLOB '*[^a-zA-Z0-9._-]*')),
  clarify_depth       INTEGER NOT NULL DEFAULT 0,
  clarify_depth_cap   INTEGER NOT NULL DEFAULT 2147483647,
  open_pair_cap       INTEGER NOT NULL DEFAULT 50
                      CHECK (open_pair_cap BETWEEN 1 AND 50),
  uncollected_flag_ms INTEGER NOT NULL,
  stalled_flag_ms     INTEGER NOT NULL,
  opened_utc          TEXT    NOT NULL,
  delivered_utc       TEXT,
  closed_utc          TEXT,
  request_hash        TEXT    NOT NULL,
  -- 'accepted' is an agent's Request to the person, closed by the agent because the person's reply on it
  -- finished it (SPEC.md 5.6); no Result is written for it, and the requester's closing note was written at the
  -- instant it closed. 'withdrawn' is one the agent took back while the person had not replied; the requester's reason
  -- was written at the instant it closed.
  outcome             TEXT    CHECK (outcome IN ('complete', 'blocked', 'closed', 'settled', 'accepted', 'withdrawn')),
  settled_by          INTEGER REFERENCES exchanges(id),
  conversation_id     TEXT    NOT NULL REFERENCES conversations(id),
  version             INTEGER NOT NULL DEFAULT 0,

  CHECK (requester <> receiver),
  CHECK (owed_by IN (requester, receiver)),
  CHECK (clarify_depth >= 0 AND clarify_depth <= clarify_depth_cap),
  CHECK (clarify_depth_cap BETWEEN 0 AND 1000 OR clarify_depth_cap = 2147483647),
  CHECK (uncollected_flag_ms > 0 AND stalled_flag_ms > 0),
  CHECK ((state = 'CLOSED') = (closed_utc IS NOT NULL)),
  CHECK ((state = 'CLOSED') = (outcome IS NOT NULL)),
  CHECK ((outcome IS 'settled') = (settled_by IS NOT NULL)),
  CHECK (settled_by IS NULL OR settled_by <> id),
  CHECK (pair_key = min(requester, receiver) || char(31) || max(requester, receiver))
) STRICT;

INSERT INTO exchanges_017 (id, pair_key, requester, receiver, owed_by, state, request_group, clarify_depth, clarify_depth_cap, open_pair_cap, uncollected_flag_ms, stalled_flag_ms, opened_utc, delivered_utc, closed_utc, request_hash, outcome, settled_by, conversation_id, version)
SELECT id, pair_key, requester, receiver, owed_by, state, request_group, clarify_depth, clarify_depth_cap, open_pair_cap, uncollected_flag_ms, stalled_flag_ms, opened_utc, delivered_utc, closed_utc, request_hash, outcome, settled_by, conversation_id, version
  FROM exchanges
 ORDER BY id;

-- An id once used is never given again. The new table's counter knows only the highest id that survived, and a purge
-- removes exchanges, so the old counter is carried across, as 005 does.
INSERT INTO sqlite_sequence (name, seq)
SELECT 'exchanges_017', 0 WHERE NOT EXISTS (SELECT 1 FROM sqlite_sequence WHERE name = 'exchanges_017');

UPDATE sqlite_sequence
   SET seq = max(seq, coalesce((SELECT seq FROM sqlite_sequence WHERE name = 'exchanges'), 0))
 WHERE name = 'exchanges_017';

DROP TRIGGER tr_a_reserved_conversation_opens_with_the_person;
DROP TRIGGER tr_question_is_the_facilitators;
DROP TRIGGER tr_a_check_asks_with_the_persons_requests;

DROP TABLE exchanges;

ALTER TABLE exchanges_017 RENAME TO exchanges;

CREATE UNIQUE INDEX ux_exchange_conversation ON exchanges(id, conversation_id);

CREATE UNIQUE INDEX ux_open_request
  ON exchanges(requester, receiver, request_hash) WHERE state = 'OPEN';

CREATE INDEX ix_exchanges_owed_by ON exchanges(owed_by);

CREATE INDEX ix_exchanges_conversation ON exchanges(conversation_id, state, closed_utc);

CREATE TRIGGER tr_open_pair_cap BEFORE INSERT ON exchanges
WHEN NEW.state = 'OPEN' AND NEW.open_pair_cap < 50
BEGIN
  SELECT RAISE(ABORT, 'open_pair_cap reached')
   WHERE (SELECT count(*) FROM exchanges
           WHERE state = 'OPEN' AND requester = NEW.requester AND receiver = NEW.receiver)
         >= NEW.open_pair_cap;
END;

CREATE TRIGGER tr_closed_exchange_stays_closed BEFORE UPDATE OF state ON exchanges
WHEN OLD.state = 'CLOSED' AND NEW.state <> 'CLOSED'
BEGIN
  SELECT RAISE(ABORT, 'a closed exchange stays closed');
END;

CREATE TRIGGER tr_closed_conversation_stays_closed BEFORE INSERT ON exchanges
BEGIN
  SELECT RAISE(ABORT, 'conversation is closed')
   WHERE EXISTS (SELECT 1 FROM conversations
                  WHERE id = NEW.conversation_id AND state = 'CLOSED');
END;

CREATE TRIGGER tr_an_outcome_has_its_result BEFORE UPDATE OF outcome ON exchanges
WHEN NEW.outcome IS NOT NULL AND OLD.outcome IS NULL
BEGIN
  SELECT RAISE(ABORT, 'an exchange closes on a result from its receiver')
   WHERE NEW.outcome NOT IN ('closed', 'settled', 'accepted', 'withdrawn')
     AND NOT EXISTS (SELECT 1 FROM messages
                      WHERE exchange_id = NEW.id AND type = 'result'
                        AND from_agent = NEW.receiver
                        AND responder_model <> 'parley:broker');

  SELECT RAISE(ABORT, 'a closed exchange carries the broker''s closed result')
   WHERE NEW.outcome = 'closed'
     AND NOT EXISTS (SELECT 1 FROM messages
                      WHERE exchange_id = NEW.id AND type = 'result'
                        AND responder_model = 'parley:broker');

  -- SPEC.md §5.6: settled only by the agent that asked, only a question to the person, and only beside a reply it
  -- wrote at that instant on a Request the person opened with it in the same conversation. The instant is what lets a
  -- surface show, beside that reply, what it settled.
  SELECT RAISE(ABORT, 'a question is settled only by its requester''s reply to the person')
   WHERE NEW.outcome = 'settled'
     AND NOT EXISTS (SELECT 1 FROM exchanges AS s
                       JOIN agents AS p ON p.name = NEW.receiver
                       JOIN messages AS m ON m.exchange_id = s.id
                      WHERE s.id = NEW.settled_by
                        AND s.conversation_id = NEW.conversation_id
                        AND s.requester = NEW.receiver
                        AND s.receiver = NEW.requester
                        AND p.adapter = 'parley-console'
                        AND m.from_agent = NEW.requester
                        AND m.type IN ('clarify', 'result')
                        AND m.created_utc = NEW.closed_utc);

  -- SPEC.md 5.6: accepted only by the agent that asked the person, on its own turn, beside its closing note at that
  -- instant, and never by Parley.
  SELECT RAISE(ABORT, 'a request is accepted only by its requester''s note after the person''s reply')
   WHERE NEW.outcome = 'accepted'
     AND (OLD.owed_by <> OLD.requester
          OR NOT EXISTS (SELECT 1 FROM agents AS p
                          WHERE p.name = NEW.receiver AND p.adapter = 'parley-console')
          OR EXISTS (SELECT 1 FROM agents AS a
                      WHERE a.name = NEW.requester AND a.adapter = 'parley-facilitator')
          OR NOT EXISTS (SELECT 1 FROM messages AS m
                          WHERE m.exchange_id = NEW.id
                            AND m.from_agent = NEW.requester
                            AND m.type = 'clarify'
                            AND m.created_utc = NEW.closed_utc));

  -- SPEC.md 5.6: withdrawn only by the agent that asked the person, while the person owes the next move, beside its reason
  -- at that instant, and never by Parley.
  SELECT RAISE(ABORT, 'a request is withdrawn only by its requester''s reason before the person''s reply')
   WHERE NEW.outcome = 'withdrawn'
     AND (OLD.owed_by <> OLD.receiver
          OR NOT EXISTS (SELECT 1 FROM agents AS p
                          WHERE p.name = NEW.receiver AND p.adapter = 'parley-console')
          OR EXISTS (SELECT 1 FROM agents AS a
                      WHERE a.name = NEW.requester AND a.adapter = 'parley-facilitator')
          OR NOT EXISTS (SELECT 1 FROM messages AS m
                          WHERE m.exchange_id = NEW.id
                            AND m.from_agent = NEW.requester
                            AND m.type = 'clarify'
                            AND m.created_utc = NEW.closed_utc));
END;

CREATE TRIGGER tr_a_moved_exchange_may_go_there
BEFORE UPDATE OF conversation_id ON exchanges
WHEN NEW.conversation_id IS NOT OLD.conversation_id
BEGIN
  SELECT RAISE(ABORT, 'a closed conversation stays closed')
   WHERE (SELECT state FROM conversations WHERE id = NEW.conversation_id) = 'CLOSED';
  SELECT RAISE(ABORT, 'a roadmap item''s conversation takes part in no move')
   WHERE EXISTS (SELECT 1 FROM roadmap_item_conversations
                  WHERE conversation_id IN (OLD.conversation_id, NEW.conversation_id));
  SELECT RAISE(ABORT, 'an ownership conversation takes part in no move')
   WHERE OLD.conversation_id GLOB 'owns-*' OR NEW.conversation_id GLOB 'owns-*'
      OR EXISTS (SELECT 1 FROM ownership_questions WHERE exchange_id = OLD.id);
END;

CREATE TRIGGER tr_a_reserved_conversation_opens_with_the_person
BEFORE INSERT ON messages
WHEN EXISTS (SELECT 1 FROM roadmap_item_conversations c WHERE c.conversation_id = NEW.conversation_id)
 AND NOT EXISTS (SELECT 1 FROM exchanges x
                   JOIN agents p ON p.name = x.requester AND p.adapter = 'parley-console'
                  WHERE x.conversation_id = NEW.conversation_id)
 AND NOT EXISTS (SELECT 1 FROM agents a
                  WHERE a.name = NEW.from_agent AND a.adapter = 'parley-console')
BEGIN
  SELECT RAISE(ABORT, 'a roadmap item''s conversation is opened by the person');
END;

CREATE TRIGGER tr_question_is_the_facilitators
BEFORE INSERT ON ownership_questions
WHEN NEW.state <> 'asked'
  OR NOT EXISTS (SELECT 1
                   FROM exchanges e JOIN agents f ON f.name = e.requester
                  WHERE e.id = NEW.exchange_id
                    AND e.receiver = NEW.agent
                    AND f.adapter = 'parley-facilitator')
  OR EXISTS (SELECT 1 FROM agents a
              WHERE a.name = NEW.agent
                AND a.adapter IN ('parley-facilitator', 'parley-console'))
BEGIN
  SELECT RAISE(ABORT, 'a question is the facilitator''s own Request to an agent, and starts asked');
END;

CREATE TRIGGER tr_a_check_asks_with_the_persons_requests
BEFORE INSERT ON roadmap_check_asked
WHEN NOT EXISTS (SELECT 1 FROM exchanges
                  WHERE id = NEW.exchange_id
                    AND substr(requester, 1, instr(requester, '@') - 1) = 'human-user')
BEGIN
  SELECT RAISE(ABORT, 'a roadmap check asks only with the person''s Requests');
END;
