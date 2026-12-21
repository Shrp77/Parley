-- Migration 015. Upgrades a schema 14 store in place and keeps every row (SPEC.md 9.2).
--
-- A participant is anyone that placed a file in a conversation (SPEC.md 5.0), the person too. Until schema 15 a file the person
-- placed made nobody a participant, so the person is added now to every conversation holding one of their files. The person's
-- file has no placer, and the person's seat is the agent whose adapter is the console's; a store with no seat yet adds nobody.
INSERT INTO conversation_participants (conversation_id, agent, joined_utc)
SELECT f.conversation_id, a.name, min(f.placed_utc)
  FROM shared_files f
  JOIN conversations c ON c.id = f.conversation_id
  JOIN agents a ON a.adapter = 'parley-console'
 WHERE f.placed_by IS NULL
 GROUP BY f.conversation_id, a.name
    ON CONFLICT (conversation_id, agent) DO NOTHING;
