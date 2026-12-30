-- Up
-- Watch events were read with the wrong field name. Streaming only publishes at 90% or more.
UPDATE interactions SET interaction_type = 'complete', completion_pct = 100
WHERE interaction_type = 'view' AND completion_pct = 0 AND rating IS NULL;

-- Down
-- Irreversible data fix.
