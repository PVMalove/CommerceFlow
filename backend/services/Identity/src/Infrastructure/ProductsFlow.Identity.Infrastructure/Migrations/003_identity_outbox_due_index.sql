-- Run as its own migration outside an explicit transaction.
CREATE INDEX CONCURRENTLY ix_identity_outbox_due
    ON outbox_messages ((COALESCE(next_attempt_at, occurred_at)), id)
    WHERE published_at IS NULL;
