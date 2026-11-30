ALTER TABLE outbox_messages ADD COLUMN IF NOT EXISTS lease_id uuid;
CREATE INDEX IF NOT EXISTS ix_outbox_messages_due
    ON outbox_messages (COALESCE(next_attempt_at, occurred_at), id)
    WHERE published_at IS NULL;
